using System;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Rendering;

namespace DynamicBackpacks.Game
{
    /// <summary>
    /// A readable copy of a mesh that has no CPU copy (isReadable false, as WTT-CAG and many other
    /// modded packs ship). Every vertex stream and the index buffer are read back from the graphics
    /// card once, one buffer per frame, and written byte for byte into a new mesh with the same layout,
    /// sub-meshes, bind poses and bounds. The original is only read, never changed.
    /// <para>
    /// SPT 5.0: 4.1 read them asynchronously, but EFT 1.3.5 was built without AsyncGPUReadback (every
    /// call throws), so each buffer is a short wait for the graphics card instead: once per mesh per
    /// session, and only for packs shipped without a CPU copy. The data is written back through raw
    /// pointers: the generic byte overloads only exist in an IL2CPP game if the game itself used them.
    /// </para>
    /// </summary>
    internal sealed class GpuMeshCopy
    {
        private sealed class Read
        {
            internal GraphicsBuffer Buffer;
            internal byte[] Bytes;
        }

        /// <summary>
        /// Off on EFT 1.3.5: GraphicsBuffer.count on a mesh's buffer is an access violation in Step, which ends the game
        /// (no catch can stop it; 3 crashes at the raid's character screen, 2026-12-23). These packs keep their vanilla shape.
        /// </summary>
        private static readonly bool Usable = false;

        private readonly Mesh _source;
        private readonly Read[] _reads;     // the vertex streams, then the index buffer

        internal string Failure { get; private set; }

        internal GpuMeshCopy(Mesh source)
        {
            _source = source;
            if (!Usable)
            {
                _reads = Array.Empty<Read>();
                Failure = "it ships without a readable copy, and reading it from the graphics card crashes this game version";
                return;
            }
            int streams = source.vertexBufferCount;
            _reads = new Read[streams + 1];
            try
            {
                for (int s = 0; s < streams; s++) _reads[s] = Ask(source.GetVertexBuffer(s));
                _reads[streams] = Ask(source.GetIndexBuffer());
            }
            catch (Exception e) { Fail("could not read it from the graphics card: " + e.Message); }
        }

        private static Read Ask(GraphicsBuffer buffer)
        {
            if (buffer == null) throw new InvalidOperationException("no GPU buffer");
            return new Read { Buffer = buffer };
        }

        private void Fail(string why)
        {
            Failure = why;
            foreach (var read in _reads)
            {
                read?.Buffer?.Dispose();
                if (read != null) read.Buffer = null;
            }
        }

        internal bool Done => Failure == null && Array.TrueForAll(_reads, r => r.Bytes != null);

        /// <summary>Every frame until <see cref="Done"/> or <see cref="Failure"/>: reads the next buffer. True when finished either way.</summary>
        internal bool Step()
        {
            if (Failure != null) return true;
            try
            {
                foreach (var read in _reads)
                {
                    if (read.Bytes != null) continue;
                    var data = new Il2CppStructArray<byte>(read.Buffer.count * read.Buffer.stride);
                    read.Buffer.GetData(data.Cast<Il2CppSystem.Array>());
                    read.Bytes = data.AsSpan().ToArray();
                    GC.KeepAlive(data);
                    read.Buffer.Dispose();
                    read.Buffer = null;
                    break;
                }
            }
            catch (Exception e) { Fail("could not read it from the graphics card: " + e.Message); }
            return Failure != null || Done;
        }

        /// <summary>
        /// The readable copy, or null with <paramref name="why"/>. Checked before use: its vertices
        /// must fill the original's bounds and every vertex must carry bone weights.
        /// </summary>
        internal Mesh Build(out string why)
        {
            why = Failure;
            if (!Done)
            {
                why = Failure ?? "not read yet";
                return null;
            }
            var src = _source;
            Mesh copy = null;
            try
            {
                if (src == null) throw new InvalidOperationException("the original was unloaded meanwhile");
                int n = src.vertexCount;
                copy = new Mesh();
                copy.name = src.name + " (readable)";
                copy.indexFormat = src.indexFormat;
                copy.SetVertexBufferParams(n, src.GetVertexAttributes());
                const MeshUpdateFlags quiet = MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices |
                                              MeshUpdateFlags.DontNotifyMeshUsers | MeshUpdateFlags.DontResetBoneBounds;
                int streams = _reads.Length - 1;
                for (int s = 0; s < streams; s++)
                {
                    int length = src.GetVertexBufferStride(s) * n;
                    var bytes = _reads[s].Bytes;
                    if (bytes.Length < length) throw new InvalidOperationException($"vertex stream {s} came back short");
                    var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                    try { copy.InternalSetVertexBufferData(s, pin.AddrOfPinnedObject(), 0, 0, length, 1, quiet); }
                    finally { pin.Free(); }
                }

                var indices = _reads[streams].Bytes;
                int size = src.indexFormat == IndexFormat.UInt32 ? 4 : 2;
                int indexCount = indices.Length / size;
                copy.SetIndexBufferParams(indexCount, src.indexFormat);
                var pinned = GCHandle.Alloc(indices, GCHandleType.Pinned);
                try { copy.InternalSetIndexBufferData(pinned.AddrOfPinnedObject(), 0, 0, indexCount, size, quiet); }
                finally { pinned.Free(); }

                int subMeshes = src.subMeshCount;
                copy.subMeshCount = subMeshes;
                for (int i = 0; i < subMeshes; i++) copy.SetSubMesh(i, src.GetSubMesh(i), quiet);
                copy.bindposes = src.bindposes;
                copy.bounds = src.bounds;

                Check(copy, src);
                return copy;
            }
            catch (Exception e)
            {
                if (copy != null) UnityEngine.Object.Destroy(copy);
                why = "could not rebuild it from the graphics card's copy: " + e.Message;
                return null;
            }
        }

        /// <summary>A failed read comes back as zeros or garbage: refuse anything that does not look like the original.</summary>
        private static void Check(Mesh copy, Mesh src)
        {
            // Fields only in the loops: Bounds' and Vector3's own members are native calls on IL2CPP.
            var bounds = src.bounds;
            Vector3 c = bounds.m_Center, e = bounds.m_Extents;
            double diagonal = 2 * Math.Sqrt(e.x * e.x + e.y * e.y + e.z * e.z);
            float slack = (float)(diagonal * 0.01 + 0.0025);
            var vertexArray = copy.vertices;
            var vertices = vertexArray.AsSpan();
            int inside = 0;
            float x0 = float.MaxValue, y0 = float.MaxValue, z0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue, z1 = float.MinValue;
            for (int i = 0; i < vertices.Length; i++)
            {
                float x = vertices[i].x, y = vertices[i].y, z = vertices[i].z;
                if (Math.Abs(x - c.x) <= e.x + slack && Math.Abs(y - c.y) <= e.y + slack && Math.Abs(z - c.z) <= e.z + slack) inside++;
                x0 = Math.Min(x0, x); y0 = Math.Min(y0, y); z0 = Math.Min(z0, z);
                x1 = Math.Max(x1, x); y1 = Math.Max(y1, y); z1 = Math.Max(z1, z);
            }
            int count = vertices.Length;
            GC.KeepAlive(vertexArray);
            double dx = (double)x1 - x0, dy = (double)y1 - y0, dz = (double)z1 - z0;
            if (count == 0 || inside < count * 0.98f || Math.Sqrt(dx * dx + dy * dy + dz * dz) < diagonal * 0.5)
                throw new InvalidOperationException($"vertices do not match the original ({inside} of {count} inside its bounds)");

            if (!src.HasVertexAttribute(VertexAttribute.BlendIndices)) return;   // a static mesh: no bones to check
            var weightArray = copy.boneWeights;
            if (weightArray == null || weightArray.Length != count) throw new InvalidOperationException("bone weights did not come across");
            var weights = weightArray.AsSpan();
            int bones = src.bindposes.Length, bad = 0;
            for (int i = 0; i < weights.Length; i++)
            {
                ref var w = ref weights[i];
                float sum = w.m_Weight0 + w.m_Weight1 + w.m_Weight2 + w.m_Weight3;
                if (!(sum >= 0.95f && sum <= 1.05f) || w.m_BoneIndex0 >= bones || w.m_BoneIndex1 >= bones || w.m_BoneIndex2 >= bones || w.m_BoneIndex3 >= bones) bad++;
            }
            GC.KeepAlive(weightArray);
            if (bad > count / 100) throw new InvalidOperationException($"{bad} vertices have broken bone weights");
        }
    }
}
