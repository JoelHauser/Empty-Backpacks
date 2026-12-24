using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace DynamicBackpacks.Core
{
    /// <summary>A whole mesh as its bundle stores it: what the deformer reads, plus the rest needed to rebuild it.</summary>
    public sealed class MeshData
    {
        /// <summary>Everything but the bone names (those come from the live model). Static mesh: zero weights, no bind poses.</summary>
        public MeshInput Input;
        public bool HasNormals, HasBones;
        /// <summary>Tangent handedness per vertex; null without tangents.</summary>
        public float[] TangentW;
        /// <summary>Four bytes (r g b a) per vertex, or null.</summary>
        public byte[] Colors;
        /// <summary>Second UV set, two floats per vertex, or null.</summary>
        public float[] Uv2;
        /// <summary>One triangle list per sub-mesh.</summary>
        public int[][] SubMeshes;
        public V3 Center, Extents;
    }

    /// <summary>
    /// Reads meshes straight out of a Unity asset bundle file. EFT 1.3.5 ships every pack mesh without a
    /// CPU copy, and reading one back from the graphics card crashes the game, so the numbers come from
    /// the file the game loaded the mesh from. Plain managed code (no Unity types): a bad file is an
    /// exception, never a crash, and it runs on a worker thread and in the offline harness.
    /// <para>
    /// Handles UnityFS with LZ4 or stored blocks, serialized files 22 and 23 (Unity 2022 to 6000.5) with
    /// type trees, and uncompressed meshes: every pack in the game. Anything else throws.
    /// </para>
    /// </summary>
    public sealed class BundleReader : IDisposable
    {
        private struct Block { internal long Start, FileStart; internal int Size, Packed, Kind; }
        private sealed class Entry { internal string Path; internal long Offset, Size; }

        private const int MeshClass = 43;
        private const int MaxBlock = 64 << 20, MaxObject = 256 << 20;

        private readonly Stream _file;
        private readonly List<Block> _blocks = new List<Block>();
        private readonly List<Entry> _entries = new List<Entry>();
        private int _cachedBlock = -1;
        private byte[] _cached;

        /// <summary>Every mesh in the bundle. One that can't be read is reported to <paramref name="skipped"/>, not thrown.</summary>
        public static List<MeshData> ReadMeshes(string path, Action<string> skipped = null)
        {
            // The game has the file open too.
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var bundle = new BundleReader(file))
                return bundle.Meshes(skipped);
        }

        private BundleReader(Stream file)
        {
            _file = file;
            var head = new Cursor(ReadFile(0, (int)Math.Min(1024, file.Length)), bigEndian: true);
            if (head.CString() != "UnityFS") throw new InvalidDataException("not a UnityFS bundle");
            uint version = head.U32();
            if (version < 6 || version > 8) throw new InvalidDataException("bundle format " + version);
            head.CString();
            head.CString();
            head.I64();
            int packed = head.I32(), size = head.I32();
            uint flags = head.U32();
            if (version >= 7) head.Align(16);
            long at = head.Position;
            bool atEnd = (flags & 0x80) != 0;
            var info = new Cursor(Unpack(ReadFile(atEnd ? file.Length - packed : at, packed), size, (int)(flags & 0x3f)), bigEndian: true);
            long data = atEnd ? at : at + packed;
            if ((flags & 0x200) != 0) data = (data + 15) & ~15L;

            info.Skip(16);
            int blocks = info.Count(10);
            long start = 0;
            for (int i = 0; i < blocks; i++)
            {
                var b = new Block { Start = start, FileStart = data, Size = info.I32(), Packed = info.I32(), Kind = info.U16() & 0x3f };
                if (b.Size < 0 || b.Packed < 0 || b.Size > MaxBlock) throw new InvalidDataException("bad block size");
                _blocks.Add(b);
                start += b.Size;
                data += b.Packed;
            }
            int entries = info.Count(21);
            for (int i = 0; i < entries; i++)
            {
                var e = new Entry { Offset = info.I64(), Size = info.I64() };
                info.U32();
                e.Path = info.CString();
                if (e.Offset < 0 || e.Size < 0 || e.Offset + e.Size > start) throw new InvalidDataException("bad file entry");
                _entries.Add(e);
            }
        }

        public void Dispose() => _file.Dispose();

        private byte[] ReadFile(long offset, int count)
        {
            if (offset < 0 || count < 0 || offset + count > _file.Length) throw new InvalidDataException("file is cut short");
            var bytes = new byte[count];
            _file.Position = offset;
            int done = 0;
            while (done < count)
            {
                int n = _file.Read(bytes, done, count - done);
                if (n <= 0) throw new EndOfStreamException();
                done += n;
            }
            return bytes;
        }

        /// <summary>Bytes of a file inside the bundle; only the blocks it touches are unpacked (packs carry big textures).</summary>
        private byte[] Read(Entry e, long offset, long count)
        {
            if (offset < 0 || count < 0 || count > MaxObject || offset + count > e.Size) throw new InvalidDataException("read outside " + e.Path);
            var result = new byte[count];
            long from = e.Offset + offset, end = from + count;
            int lo = 0, hi = _blocks.Count;
            while (lo + 1 < hi)
            {
                int mid = (lo + hi) / 2;
                if (_blocks[mid].Start <= from) lo = mid; else hi = mid;
            }
            for (int i = lo; i < _blocks.Count && _blocks[i].Start < end; i++)
            {
                var b = _blocks[i];
                long a = Math.Max(from, b.Start), z = Math.Min(end, b.Start + b.Size);
                if (z <= a) continue;
                if (_cachedBlock != i)
                {
                    _cached = Unpack(ReadFile(b.FileStart, b.Packed), b.Size, b.Kind);
                    _cachedBlock = i;
                }
                Buffer.BlockCopy(_cached, (int)(a - b.Start), result, (int)(a - from), (int)(z - a));
            }
            return result;
        }

        private static byte[] Unpack(byte[] packed, int size, int kind)
        {
            if (size < 0 || size > MaxBlock) throw new InvalidDataException("bad block size");
            if (kind == 0)
            {
                if (packed.Length != size) throw new InvalidDataException("bad stored block");
                return packed;
            }
            if (kind != 2 && kind != 3) throw new InvalidDataException("compression " + kind + " is not supported");
            return Lz4(packed, size);
        }

        /// <summary>One LZ4 block. Array bounds checks make bad data an exception.</summary>
        internal static byte[] Lz4(byte[] src, int size)
        {
            var dst = new byte[size];
            int s = 0, d = 0;
            while (s < src.Length)
            {
                int token = src[s++];
                int literals = token >> 4;
                if (literals == 15)
                {
                    int b;
                    do { b = src[s++]; literals += b; } while (b == 255);
                }
                Buffer.BlockCopy(src, s, dst, d, literals);
                s += literals;
                d += literals;
                if (s >= src.Length) break;      // the last sequence has no match
                int back = src[s] | src[s + 1] << 8;
                s += 2;
                if (back == 0 || back > d) throw new InvalidDataException("bad LZ4 data");
                int length = token & 15;
                if (length == 15)
                {
                    int b;
                    do { b = src[s++]; length += b; } while (b == 255);
                }
                length += 4;
                int m = d - back;
                for (int i = 0; i < length; i++) dst[d++] = dst[m++];     // may overlap itself on purpose
            }
            if (d != size) throw new InvalidDataException("LZ4 block came out short");
            return dst;
        }

        // ---- serialized files --------------------------------------------------------------

        private List<MeshData> Meshes(Action<string> skipped)
        {
            var result = new List<MeshData>();
            foreach (var e in _entries)
            {
                if (e.Path.EndsWith(".resS", StringComparison.Ordinal) || e.Path.EndsWith(".resource", StringComparison.Ordinal)) continue;
                ReadSerialized(e, result, skipped);
            }
            return result;
        }

        private void ReadSerialized(Entry e, List<MeshData> result, Action<string> skipped)
        {
            var h = new Cursor(Read(e, 0, 48), bigEndian: true);
            h.Skip(8);
            uint version = h.U32();
            if (version != 22 && version != 23) throw new InvalidDataException("serialized file format " + version);
            h.Skip(4);
            bool bigEndian = h.U8() != 0;
            h.Skip(3);
            uint metadata = h.U32();
            h.I64();
            long dataOffset = h.I64();

            var c = new Cursor(Read(e, 48, metadata), bigEndian);
            c.CString();
            c.I32();
            if (c.U8() == 0) throw new InvalidDataException("no type trees");
            int types = c.Count(23);
            var classes = new int[types];
            Node tree = null;
            int meshType = -1;
            for (int i = 0; i < types; i++)
            {
                classes[i] = c.I32();
                c.Skip(3);
                if (classes[i] == 114) c.Skip(16);
                c.Skip(16);
                if (version >= 23)
                {
                    c.Skip(20);     // a second hash and the tree's size
                    if (c.U32() != 0x7474686d) throw new InvalidDataException("type tree tag");   // "mhtt"
                    c.I32();
                }
                int nodes = c.Count(32), strings = c.Count(1);
                int nodesAt = c.Position;
                c.Skip(checked(nodes * 32 + strings));
                if (classes[i] == MeshClass)
                {
                    tree = Node.Parse(c, nodesAt, nodes, strings);
                    meshType = i;
                }
                c.Skip(checked(c.Count(4) * 4));     // type dependencies
            }
            int objects = c.Count(20);
            for (int i = 0; i < objects; i++)
            {
                c.Align(4);
                c.I64();
                long at = c.I64();
                uint size = c.U32();
                int type = c.I32();
                if (type != meshType || tree == null) continue;
                string name = "a mesh";
                try
                {
                    var fields = (Dictionary<string, object>)tree.Read(new Cursor(Read(e, dataOffset + at, size), bigEndian));
                    name = (string)fields["m_Name"];
                    if (bigEndian) throw new InvalidDataException("big-endian data");
                    result.Add(Decode(name, fields));
                }
                catch (Exception ex) { skipped?.Invoke(name + ": " + ex.Message); }
            }
        }

        // ---- meshes ------------------------------------------------------------------------

        private MeshData Decode(string name, Dictionary<string, object> f)
        {
            if (Convert.ToInt32(f["m_MeshCompression"]) != 0) throw new InvalidDataException("compressed mesh");
            var vd = (Dictionary<string, object>)f["m_VertexData"];
            int n = checked((int)Convert.ToInt64(vd["m_VertexCount"]));
            var bytes = (Raw)vd["m_DataSize"];
            byte[] data = bytes.Bytes;
            var stream = (Dictionary<string, object>)f["m_StreamData"];
            long streamed = Convert.ToInt64(stream["size"]);
            if (streamed > 0)
            {
                string path = (string)stream["path"];
                string file = path.Substring(path.LastIndexOf('/') + 1);
                var e = _entries.Find(x => string.Equals(x.Path, file, StringComparison.OrdinalIgnoreCase));
                if (e == null) throw new InvalidDataException("its data is in another bundle");
                data = Read(e, Convert.ToInt64(stream["offset"]), streamed);
            }

            var channels = new Channels(Structs(vd["m_Channels"]), data, n);
            var positions = channels.Floats(0, 3, required: true);
            var input = new MeshInput { Name = name, Positions = Vectors(positions, 3), BoneNames = null };
            var result = new MeshData { Input = input };
            var normals = channels.Floats(1, 3);
            result.HasNormals = normals != null;
            input.Normals = normals != null ? Vectors(normals, 3) : new V3[n];
            var tangents = channels.Floats(2, 4);
            if (tangents != null)
            {
                input.Tangents = Vectors(tangents, 4);
                result.TangentW = new float[n];
                for (int i = 0; i < n; i++) result.TangentW[i] = tangents[i * 4 + 3];
            }
            var colors = channels.Floats(3, 4);
            if (colors != null)
            {
                result.Colors = new byte[n * 4];
                for (int i = 0; i < colors.Length; i++) result.Colors[i] = (byte)Math.Round(Math.Max(0f, Math.Min(1f, colors[i])) * 255f);
            }
            input.Uv = channels.Floats(4, 2);
            result.Uv2 = channels.Floats(5, 2);

            input.BoneIndices = new int[n * 4];
            input.BoneWeights = new float[n * 4];
            var poses = (Raw)f["m_BindPose"];
            input.Bindposes = poses.Floats();
            int bones = input.Bindposes.Length / 16;
            var indices = channels.Floats(13, 4);
            if (indices != null && bones > 0)
            {
                var weights = channels.Floats(12, 4);
                for (int i = 0; i < n; i++)
                {
                    float sum = 0f;
                    for (int k = 0; k < 4; k++)
                    {
                        int bone = (int)indices[i * 4 + k];
                        // One bone per vertex is stored without weights.
                        float w = weights != null ? weights[i * 4 + k] : k == 0 ? 1f : 0f;
                        if (bone < 0 || bone >= bones) throw new InvalidDataException("bone index " + bone + " of " + bones);
                        input.BoneIndices[i * 4 + k] = bone;
                        input.BoneWeights[i * 4 + k] = w;
                        sum += w;
                    }
                    if (!(sum > 0.95f && sum < 1.05f)) throw new InvalidDataException("bone weights add up to " + sum);
                }
                result.HasBones = true;
            }

            var index = (Raw)f["m_IndexBuffer"];
            int width = Convert.ToInt32(f["m_IndexFormat"]) == 0 ? 2 : 4;
            var subs = Structs(f["m_SubMeshes"]);
            result.SubMeshes = new int[subs.Count][];
            var all = new List<int>();
            for (int s = 0; s < subs.Count; s++)
            {
                var sub = subs[s];
                if (Convert.ToInt32(sub["topology"]) != 0) throw new InvalidDataException("not made of triangles");
                int at = checked((int)Convert.ToInt64(sub["firstByte"])), count = checked((int)Convert.ToInt64(sub["indexCount"]));
                int vertexBase = checked((int)Convert.ToInt64(sub["baseVertex"]));
                if (count % 3 != 0 || (long)at + (long)count * width > index.Bytes.Length) throw new InvalidDataException("bad triangle range");
                var triangles = new int[count];
                for (int i = 0; i < count; i++)
                {
                    int v = (width == 2 ? BitConverter.ToUInt16(index.Bytes, at + i * 2) : BitConverter.ToInt32(index.Bytes, at + i * 4)) + vertexBase;
                    if (v < 0 || v >= n) throw new InvalidDataException("triangle uses vertex " + v + " of " + n);
                    triangles[i] = v;
                }
                result.SubMeshes[s] = triangles;
                all.AddRange(triangles);
            }
            input.Triangles = all.ToArray();

            var box = (Dictionary<string, object>)f["m_LocalAABB"];
            result.Center = Vector(box["m_Center"]);
            result.Extents = Vector(box["m_Extent"]);
            CheckBounds(result);
            return result;
        }

        /// <summary>Vertices outside the mesh's own box mean the data was misread.</summary>
        private static void CheckBounds(MeshData m)
        {
            float slack = m.Extents.Length * 0.02f + 0.0025f;
            foreach (var p in m.Input.Positions)
            {
                var d = p - m.Center;
                if (!(Math.Abs(d.X) <= m.Extents.X + slack && Math.Abs(d.Y) <= m.Extents.Y + slack && Math.Abs(d.Z) <= m.Extents.Z + slack))
                    throw new InvalidDataException("vertices outside its bounds");
            }
        }

        private static List<Dictionary<string, object>> Structs(object list) =>
            ((List<object>)list).ConvertAll(x => (Dictionary<string, object>)x);

        private static V3 Vector(object o)
        {
            var d = (Dictionary<string, object>)o;
            return new V3((float)d["x"], (float)d["y"], (float)d["z"]);
        }

        private static V3[] Vectors(float[] a, int step)
        {
            var r = new V3[a.Length / step];
            for (int i = 0; i < r.Length; i++) r[i] = new V3(a[i * step], a[i * step + 1], a[i * step + 2]);
            return r;
        }

        /// <summary>The interleaved vertex data: streams one after another, each starting on 16 bytes.</summary>
        private sealed class Channels
        {
            // Bytes per number: float32, float16, unorm8, snorm8, unorm16, snorm16, uint8, sint8, uint16, sint16, uint32, sint32.
            private static readonly int[] Sizes = { 4, 2, 1, 1, 2, 2, 1, 1, 2, 2, 4, 4 };
            private readonly List<Dictionary<string, object>> _channels;
            private readonly byte[] _data;
            private readonly int _count;
            private readonly long[] _start = new long[16];
            private readonly int[] _stride = new int[16];

            internal Channels(List<Dictionary<string, object>> channels, byte[] data, int count)
            {
                _channels = channels;
                _data = data;
                _count = count;
                foreach (var c in channels)
                {
                    Get(c, out int stream, out int offset, out int format, out int dimension);
                    if (dimension == 0) continue;
                    if (stream >= 16 || format >= Sizes.Length) throw new InvalidDataException("vertex format " + format);
                    _stride[stream] = Math.Max(_stride[stream], (offset + Sizes[format] * dimension + 3) & ~3);
                }
                long at = 0;
                for (int s = 0; s < 16; s++)
                {
                    if (_stride[s] == 0) continue;
                    at = (at + 15) & ~15L;
                    _start[s] = at;
                    at += (long)_stride[s] * count;
                }
                if (at > data.Length) throw new InvalidDataException("vertex data is " + data.Length + " bytes, needs " + at);
            }

            private static void Get(Dictionary<string, object> c, out int stream, out int offset, out int format, out int dimension)
            {
                stream = Convert.ToInt32(c["stream"]);
                offset = Convert.ToInt32(c["offset"]);
                format = Convert.ToInt32(c["format"]);
                dimension = Convert.ToInt32(c["dimension"]) & 15;
            }

            /// <summary><paramref name="width"/> numbers per vertex (missing ones 0), or null if the mesh has no such channel.</summary>
            internal float[] Floats(int channel, int width, bool required = false)
            {
                int stream = 0, offset = 0, format = 0, dimension = 0;
                if (channel < _channels.Count) Get(_channels[channel], out stream, out offset, out format, out dimension);
                if (dimension == 0)
                {
                    if (required) throw new InvalidDataException("no vertex channel " + channel);
                    return null;
                }
                var r = new float[_count * width];
                int size = Sizes[format], take = Math.Min(width, dimension);
                for (int v = 0; v < _count; v++)
                {
                    int at = checked((int)(_start[stream] + (long)v * _stride[stream] + offset));
                    for (int k = 0; k < take; k++) r[v * width + k] = Number(format, at + k * size);
                }
                return r;
            }

            private float Number(int format, int at)
            {
                switch (format)
                {
                    case 0: return BitConverter.ToSingle(_data, at);
                    case 1: return Half(BitConverter.ToUInt16(_data, at));
                    case 2: return _data[at] / 255f;
                    case 3: return Math.Max(-1f, (sbyte)_data[at] / 127f);
                    case 4: return BitConverter.ToUInt16(_data, at) / 65535f;
                    case 5: return Math.Max(-1f, BitConverter.ToInt16(_data, at) / 32767f);
                    case 6: return _data[at];
                    case 7: return (sbyte)_data[at];
                    case 8: return BitConverter.ToUInt16(_data, at);
                    case 9: return BitConverter.ToInt16(_data, at);
                    case 10: return BitConverter.ToUInt32(_data, at);
                    default: return BitConverter.ToInt32(_data, at);
                }
            }

            private static float Half(ushort h)
            {
                int exponent = (h >> 10) & 31, mantissa = h & 1023;
                double value = exponent == 0 ? mantissa * Math.Pow(2, -24)
                    : exponent == 31 ? (mantissa == 0 ? double.PositiveInfinity : double.NaN)
                    : (1 + mantissa / 1024.0) * Math.Pow(2, exponent - 15);
                return (float)((h & 0x8000) != 0 ? -value : value);
            }
        }

        // ---- type trees --------------------------------------------------------------------

        /// <summary>An array of fixed-size elements, left as bytes.</summary>
        private sealed class Raw
        {
            internal byte[] Bytes;

            internal float[] Floats()
            {
                var r = new float[Bytes.Length / 4];
                Buffer.BlockCopy(Bytes, 0, r, 0, r.Length * 4);
                return r;
            }
        }

        /// <summary>One field of a type tree, able to read itself: a number, string, struct (dictionary) or array.</summary>
        private sealed class Node
        {
            private string _type, _name;
            private int _level;
            private bool _align;
            private readonly List<Node> _children = new List<Node>();

            internal static Node Parse(Cursor c, int at, int count, int strings)
            {
                int pool = at + count * 32;
                Node root = null;
                var path = new List<Node>();
                for (int i = 0; i < count; i++)
                {
                    int o = at + i * 32;
                    var node = new Node
                    {
                        _level = c.ByteAt(o + 2),
                        _type = Name(c, pool, strings, c.U32At(o + 4)),
                        _name = Name(c, pool, strings, c.U32At(o + 8)),
                        _align = (c.U32At(o + 20) & 0x4000) != 0,
                    };
                    if (i == 0) root = node;
                    else
                    {
                        if (node._level < 1 || node._level > path.Count) throw new InvalidDataException("bad type tree");
                        path.RemoveRange(node._level, path.Count - node._level);
                        path[node._level - 1]._children.Add(node);
                    }
                    path.Add(node);
                }
                return root;
            }

            private static string Name(Cursor c, int pool, int length, uint offset)
            {
                if ((offset & 0x80000000) != 0) return Common.TryGetValue((int)(offset & 0x7fffffff), out var s) ? s : "?";
                if (offset >= length) throw new InvalidDataException("bad type tree name");
                return c.CStringAt(pool + (int)offset);
            }

            /// <summary>Bytes of a number, 0 if this isn't one.</summary>
            private static int NumberSize(string type)
            {
                switch (type)
                {
                    case "bool": case "char": case "UInt8": case "SInt8": return 1;
                    case "short": case "SInt16": case "UInt16": case "unsigned short": return 2;
                    case "int": case "SInt32": case "UInt32": case "unsigned int": case "float": case "Type*": return 4;
                    case "long long": case "SInt64": case "UInt64": case "unsigned long long": case "FileSize": case "double": return 8;
                    default: return 0;
                }
            }

            /// <summary>Total bytes if this is always the same size with nothing aligned inside, else 0.</summary>
            private int FixedSize()
            {
                if (_align) return 0;
                if (_children.Count == 0) return NumberSize(_type);
                if (_type == "Array" || _type == "TypelessData" || _type == "string") return 0;
                int sum = 0;
                foreach (var child in _children)
                {
                    int s = child.FixedSize();
                    if (s == 0) return 0;
                    sum += s;
                }
                return sum;
            }

            internal object Read(Cursor c)
            {
                object value;
                if (_children.Count == 0) value = ReadNumber(c);
                else if (_type == "string")
                {
                    value = Encoding.UTF8.GetString(c.Bytes(c.Count(1)));
                    c.Align(4);
                }
                else if (_type == "Array" || _type == "TypelessData") value = ReadArray(c);
                else if (_children.Count == 1 && _children[0]._type == "Array") value = _children[0].Read(c);
                else
                {
                    var fields = new Dictionary<string, object>();
                    foreach (var child in _children) fields[child._name] = child.Read(c);
                    value = fields;
                }
                if (_align) c.Align(4);
                return value;
            }

            private object ReadArray(Cursor c)
            {
                // Children: the size, then the element. Numbers and matrices stay as bytes; structs are read out by name.
                var element = _children[1];
                int size = element.FixedSize();
                if (size > 0 && (element._children.Count == 0 || element._type == "Matrix4x4f"))
                    return new Raw { Bytes = c.Bytes(checked(c.Count(size) * size)) };
                int count = c.Count(1);
                var list = new List<object>(count);
                for (int i = 0; i < count; i++) list.Add(element.Read(c));
                return list;
            }

            private object ReadNumber(Cursor c)
            {
                switch (_type)
                {
                    case "float": return BitConverter.ToSingle(BitConverter.GetBytes(c.U32()), 0);
                    case "UInt32": case "unsigned int": case "Type*": return (long)c.U32();
                    case "UInt16": case "unsigned short": return (int)c.U16();
                    case "short": case "SInt16": return (int)(short)c.U16();
                }
                switch (NumberSize(_type))
                {
                    case 1: return (int)c.U8();
                    case 4: return c.I32();
                    case 8: return c.I64();
                    default: throw new InvalidDataException("unknown field type " + _type);
                }
            }

            /// <summary>Names Unity leaves out of the file, by their offset in its built-in table.</summary>
            private static readonly Dictionary<int, string> Common = Table(
                "AABB|AnimationClip|AnimationCurve|AnimationState|Array|Base|BitField|bitset|bool|char|ColorRGBA|Component|data" +
            "|deque|double|dynamic_array|FastPropertyName|first|float|Font|GameObject|Generic Mono|GradientNEW|GUID|GUIStyl" +
            "e|int|list|long long|map|Matrix4x4f|MdFour|MonoBehaviour|MonoScript|m_ByteSize|m_Curve|m_EditorClassIdentifier" +
            "|m_EditorHideFlags|m_Enabled|m_ExtensionPtr|m_GameObject|m_Index|m_IsArray|m_IsStatic|m_MetaFlag|m_Name|m_Obje" +
            "ctHideFlags|m_PrefabInternal|m_PrefabParentObject|m_Script|m_StaticEditorFlags|m_Type|m_Version|Object|pair|PP" +
            "tr<Component>|PPtr<GameObject>|PPtr<Material>|PPtr<MonoBehaviour>|PPtr<MonoScript>|PPtr<Object>|PPtr<Prefab>|P" +
            "Ptr<Sprite>|PPtr<TextAsset>|PPtr<Texture>|PPtr<Texture2D>|PPtr<Transform>|Prefab|Quaternionf|Rectf|RectInt|Rec" +
            "tOffset|second|set|short|size|SInt16|SInt32|SInt64|SInt8|staticvector|string|TextAsset|TextMesh|Texture|Textur" +
            "e2D|Transform|TypelessData|UInt16|UInt32|UInt64|UInt8|unsigned int|unsigned long long|unsigned short|vector|Ve" +
            "ctor2f|Vector3f|Vector4f|m_ScriptingClassIdentifier|Gradient|Type*|int2_storage|int3_storage|BoundsInt|m_Corre" +
            "spondingSourceObject|m_PrefabInstance|m_PrefabAsset|FileSize|Hash128|RenderingLayerMask|fixed_array|EntityId|L" +
            "oadableObjectId|LoadableSceneId");

            private static Dictionary<int, string> Table(string all)
            {
                var table = new Dictionary<int, string>();
                int at = 0;
                foreach (var s in all.Split('|'))
                {
                    table[at] = s;
                    at += s.Length + 1;
                }
                return table;
            }
        }

        /// <summary>A position in a byte array. Reading past the end throws.</summary>
        private sealed class Cursor
        {
            private readonly byte[] _b;
            private readonly bool _big;
            internal int Position { get; private set; }

            internal Cursor(byte[] bytes, bool bigEndian)
            {
                _b = bytes;
                _big = bigEndian;
            }

            private int Take(int count)
            {
                if (count < 0 || count > _b.Length - Position) throw new InvalidDataException("data ends early");
                int at = Position;
                Position += count;
                return at;
            }

            internal void Skip(int count) => Take(count);
            internal void Align(int to) => Take((to - Position % to) % to);
            internal byte U8() => _b[Take(1)];

            internal ushort U16()
            {
                int i = Take(2);
                return (ushort)(_big ? _b[i] << 8 | _b[i + 1] : _b[i + 1] << 8 | _b[i]);
            }

            internal uint U32() => At(Take(4));
            internal int I32() => (int)U32();

            internal long I64()
            {
                uint a = U32(), b = U32();
                return _big ? (long)((ulong)a << 32 | b) : (long)((ulong)b << 32 | a);
            }

            /// <summary>A count of things at least <paramref name="size"/> bytes each: refused when they can't fit.</summary>
            internal int Count(int size)
            {
                int n = I32();
                if (n < 0 || (long)n * size > _b.Length - Position) throw new InvalidDataException("bad count " + n);
                return n;
            }

            internal byte[] Bytes(int count)
            {
                var r = new byte[count];
                Buffer.BlockCopy(_b, Take(count), r, 0, count);
                return r;
            }

            internal string CString()
            {
                string s = CStringAt(Position);
                Position += Encoding.UTF8.GetByteCount(s) + 1;
                return s;
            }

            internal string CStringAt(int at)
            {
                int end = Array.IndexOf(_b, (byte)0, at);
                if (end < 0) throw new InvalidDataException("unterminated name");
                return Encoding.UTF8.GetString(_b, at, end - at);
            }

            internal byte ByteAt(int at) => _b[at];
            internal uint U32At(int at) => At(at);

            private uint At(int i) => _big
                ? (uint)(_b[i] << 24 | _b[i + 1] << 16 | _b[i + 2] << 8 | _b[i + 3])
                : (uint)(_b[i + 3] << 24 | _b[i + 2] << 16 | _b[i + 1] << 8 | _b[i]);
        }
    }
}
