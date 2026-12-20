using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace DynamicBackpacks.Game
{
    /// <summary>
    /// A readable copy of a mesh that has no CPU copy (isReadable false, as WTT-CAG and many other
    /// modded packs ship). Every vertex stream and the index buffer are read back from the graphics
    /// card once, asynchronously, and written byte for byte into a new mesh with the same layout,
    /// sub-meshes, bind poses and bounds. The original is only read, never changed.
    /// </summary>
    internal sealed class GpuMeshCopy
    {
        private readonly Mesh _source;
        private readonly byte[][] _streams;
        private byte[] _indices;
        private int _pending;

        internal bool Done => _pending == 0 && Failure == null;
        internal string Failure { get; private set; }

        internal GpuMeshCopy(Mesh source)
        {
            _source = source;
            _streams = new byte[source.vertexBufferCount][];
            try
            {
                for (int s = 0; s < _streams.Length; s++)
                {
                    int stream = s;
                    Request(source.GetVertexBuffer(s), bytes => _streams[stream] = bytes);
                }
                Request(source.GetIndexBuffer(), bytes => _indices = bytes);
            }
            catch (Exception e) { Failure = "could not read it from the graphics card: " + e.Message; }
        }

        private void Request(GraphicsBuffer buffer, Action<byte[]> keep)
        {
            if (buffer == null) throw new InvalidOperationException("no GPU buffer");
            if (!SystemInfo.supportsAsyncGPUReadback)
            {
                // Rare: a one-off stall instead.
                using (buffer)
                {
                    var bytes = new byte[buffer.count * buffer.stride];
                    buffer.GetData(bytes);
                    keep(bytes);
                }
                return;
            }
            _pending++;
            AsyncGPUReadback.Request(buffer, request =>
            {
                try
                {
                    if (request.hasError) Failure = "the graphics card reported a read error";
                    else keep(request.GetData<byte>().ToArray());
                }
                catch (Exception e) { Failure = e.Message; }
                finally
                {
                    buffer.Dispose();
                    _pending--;
                }
            });
        }

        /// <summary>
        /// The readable copy, or null with <paramref name="why"/>. Checked before use: its vertices
        /// must fill the original's bounds and every vertex must carry bone weights.
        /// </summary>
        internal Mesh Build(out string why)
        {
            why = Failure;
            if (!Done) return null;
            var src = _source;
            Mesh copy = null;
            try
            {
                int n = src.vertexCount;
                copy = new Mesh { name = src.name + " (readable)", indexFormat = src.indexFormat };
                copy.SetVertexBufferParams(n, src.GetVertexAttributes());
                const MeshUpdateFlags quiet = MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices |
                                              MeshUpdateFlags.DontNotifyMeshUsers | MeshUpdateFlags.DontResetBoneBounds;
                for (int s = 0; s < _streams.Length; s++)
                {
                    int stride = src.GetVertexBufferStride(s);
                    if (_streams[s] == null || _streams[s].Length < stride * n) throw new InvalidOperationException($"vertex stream {s} came back short");
                    copy.SetVertexBufferData(_streams[s], 0, 0, stride * n, s, quiet);
                }

                bool wide = src.indexFormat == IndexFormat.UInt32;
                int indexCount = _indices.Length / (wide ? 4 : 2);
                copy.SetIndexBufferParams(indexCount, src.indexFormat);
                if (wide)
                {
                    var ix = new uint[indexCount];
                    Buffer.BlockCopy(_indices, 0, ix, 0, indexCount * 4);
                    copy.SetIndexBufferData(ix, 0, 0, indexCount, quiet);
                }
                else
                {
                    var ix = new ushort[indexCount];
                    Buffer.BlockCopy(_indices, 0, ix, 0, indexCount * 2);
                    copy.SetIndexBufferData(ix, 0, 0, indexCount, quiet);
                }
                copy.subMeshCount = src.subMeshCount;
                for (int i = 0; i < src.subMeshCount; i++) copy.SetSubMesh(i, src.GetSubMesh(i), quiet);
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
            var vertices = copy.vertices;
            var bounds = src.bounds;
            bounds.Expand(bounds.size.magnitude * 0.02f + 0.005f);
            int inside = 0;
            var spread = new Bounds(vertices.Length > 0 ? vertices[0] : Vector3.zero, Vector3.zero);
            foreach (var v in vertices)
            {
                if (bounds.Contains(v)) inside++;
                spread.Encapsulate(v);
            }
            if (inside < vertices.Length * 0.98f || spread.size.magnitude < src.bounds.size.magnitude * 0.5f)
                throw new InvalidOperationException($"vertices do not match the original ({inside} of {vertices.Length} inside its bounds)");

            if (!src.HasVertexAttribute(VertexAttribute.BlendIndices)) return;   // a static mesh: no bones to check
            var weights = copy.boneWeights;
            if (weights.Length != vertices.Length) throw new InvalidOperationException("bone weights did not come across");
            int bones = src.bindposes.Length, bad = 0;
            foreach (var w in weights)
            {
                float sum = w.weight0 + w.weight1 + w.weight2 + w.weight3;
                if (sum < 0.95f || sum > 1.05f || w.boneIndex0 >= bones || w.boneIndex1 >= bones || w.boneIndex2 >= bones || w.boneIndex3 >= bones) bad++;
            }
            if (bad > vertices.Length / 100) throw new InvalidOperationException($"{bad} vertices have broken bone weights");
        }
    }
}
