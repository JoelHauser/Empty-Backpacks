using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using DynamicBackpacks.Core;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DynamicBackpacks.Game
{
    /// <summary>
    /// One deformable copy per vanilla pack mesh, shared by every pack instance that shows that mesh:
    /// the vanilla mesh plus an "empty" blend shape. Each instance only sets its own blend shape
    /// weight, so a hundred bots with the same pack cost one extra mesh, and the game's own skinning
    /// does the per-frame work. The vanilla mesh is never modified.
    /// <para>
    /// The shape is computed on a worker thread (pure maths, see <see cref="Deformer"/>); only
    /// reading the mesh and adding the blend shape happen on the main thread.
    /// </para>
    /// </summary>
    internal sealed class DeformedMeshes : IDisposable
    {
        internal enum State { Ready, Building, Failed }

        private sealed class Entry
        {
            internal Mesh Source;
            internal Mesh Clone;
            internal int ShapeIndex = -1;
            internal int[] VariationIndices = new int[0];
            internal int Generation = -1;
            internal Task<Built> Build;
            internal int BuildGeneration;
            internal string Failure;
            internal int FailedGeneration = -1;
            internal string Summary;
            /// <summary>For meshes without a CPU copy: the read-back from the graphics card, then its readable rebuild.</summary>
            internal GpuMeshCopy Readback;
            internal Mesh Readable;
            internal string[] BoneNames;
        }

        private sealed class Built
        {
            internal EmptyShape Shape;
            internal string Why;
            internal double Milliseconds;
        }

        internal const string ShapeName = "DynamicBackpacks.Empty";

        private readonly Dictionary<Mesh, Entry> _entries = new Dictionary<Mesh, Entry>();
        private readonly Dictionary<Mesh, int> _users = new Dictionary<Mesh, int>();
        private readonly List<Mesh> _retired = new List<Mesh>();
        private readonly Dictionary<Mesh, EmptyShape> _shapes = new Dictionary<Mesh, EmptyShape>();
        private DeformProfile _profile;
        private int _generation;
        private float _nextSweep;

        internal int Count => _entries.Count;

        internal DeformedMeshes(DeformProfile profile) => _profile = profile.Clone();

        /// <summary>New look: every mesh is rebuilt the next time it is asked for. Old copies stay on show until then.</summary>
        internal void SetProfile(DeformProfile profile)
        {
            _profile = profile.Clone();
            _generation++;
        }

        /// <summary>
        /// The deformable copy of <paramref name="source"/>. While a newer build is under way the
        /// previous copy is returned as Ready, so a settings change never flashes vanilla.
        /// </summary>
        internal State Get(Mesh source, string[] boneNames, out Mesh clone, out int shapeIndex, out int[] variations, out string info)
        {
            clone = null;
            shapeIndex = -1;
            variations = null;
            info = null;
            if (source == null) { info = "no mesh"; return State.Failed; }
            if (!_entries.TryGetValue(source, out var entry)) _entries[source] = entry = new Entry { Source = source };

            if (boneNames != null) entry.BoneNames = boneNames;
            if (entry.Generation != _generation && entry.Build == null && entry.Readback == null && entry.FailedGeneration != _generation) Start(entry);

            info = entry.Failure ?? entry.Summary;
            if (entry.Clone != null)
            {
                clone = entry.Clone;
                shapeIndex = entry.ShapeIndex;
                variations = entry.VariationIndices;
                return State.Ready;
            }
            return entry.FailedGeneration == _generation ? State.Failed : State.Building;
        }

        private void Start(Entry entry)
        {
            var source = entry.Source;
            if (!source.isReadable && entry.Readable == null)
            {
                // Modded packs often ship without a CPU copy: read it back from the graphics card
                // first (asynchronously); Tick comes back here when the readable copy is ready.
                entry.Readback = new GpuMeshCopy(source);
                Plugin.Verbose($"{source.name}: no CPU copy, reading it back from the graphics card");
                return;
            }
            MeshInput input;
            try { input = ReadInput(entry.Readable != null ? entry.Readable : source, entry.BoneNames); }
            catch (Exception e)
            {
                Fail(entry, "could not read mesh: " + e.Message);
                return;
            }
            var profile = _profile.Clone();
            entry.BuildGeneration = _generation;
            entry.Build = Task.Run(() =>
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                Deformer.TryBuild(input, profile, Deformer.DefaultFrames, out var shape, out var why);
                return new Built { Shape = shape, Why = why, Milliseconds = clock.Elapsed.TotalMilliseconds };
            });
        }

        private void Fail(Entry entry, string why)
        {
            entry.Failure = why;
            entry.FailedGeneration = _generation;
            Plugin.Verbose($"{entry.Source.name}: {why}");
        }

        /// <summary>Main thread, every frame: finish builds, drop copies nobody needs.</summary>
        internal void Tick()
        {
            foreach (var entry in _entries.Values)
            {
                if (entry.Readback != null && entry.Source != null)
                {
                    var read = entry.Readback;
                    if (read.Failure == null && !read.Done) continue;
                    entry.Readback = null;
                    var copy = read.Build(out var why);
                    if (copy == null)
                    {
                        Fail(entry, why);
                        continue;
                    }
                    entry.Readable = copy;
                    Plugin.Verbose($"{entry.Source.name}: read back from the graphics card ({copy.vertexCount} vertices)");
                    Start(entry);
                    continue;
                }
                if (entry.Build == null || !entry.Build.IsCompleted) continue;
                var task = entry.Build;
                entry.Build = null;
                if (entry.Source == null) continue;
                if (task.IsFaulted)
                {
                    Fail(entry, "build failed: " + task.Exception?.GetBaseException().Message);
                    continue;
                }
                var built = task.Result;
                if (built.Shape == null)
                {
                    Fail(entry, built.Why);
                    continue;
                }
                try { Finish(entry, built); }
                catch (Exception e) { Fail(entry, "could not add the blend shape: " + e.Message); }
            }

            float now = Time.unscaledTime;
            if (now < _nextSweep) return;
            _nextSweep = now + 5f;
            Sweep();
        }

        private void Finish(Entry entry, Built built)
        {
            var source = entry.Source;
            var clone = Object.Instantiate(entry.Readable != null ? entry.Readable : source);
            clone.name = source.name + " (DynamicBackpacks)";
            int index = clone.blendShapeCount;
            foreach (var frame in built.Shape.Frames)
                clone.AddBlendShapeFrame(ShapeName, frame.Emptiness * 100f, ToUnity(frame.DeltaPositions), ToUnity(frame.DeltaNormals), ToUnity(frame.DeltaTangents));
            var variations = new int[built.Shape.Variations.Length];
            for (int i = 0; i < variations.Length; i++)
            {
                var v = built.Shape.Variations[i];
                variations[i] = clone.blendShapeCount;
                clone.AddBlendShapeFrame(ShapeName + "." + v.Name, 100f, ToUnity(v.DeltaPositions), ToUnity(v.DeltaNormals), ToUnity(v.DeltaTangents));
            }
            clone.UploadMeshData(false);

            if (entry.Clone != null) Retire(entry.Clone);
            entry.Clone = clone;
            entry.ShapeIndex = index;
            entry.VariationIndices = variations;
            _shapes[clone] = built.Shape;
            entry.Generation = entry.BuildGeneration;
            entry.Failure = null;
            entry.Summary = built.Shape.Summary;
            Plugin.Verbose($"Built {built.Shape.Summary} in {built.Milliseconds:0.0} ms");
        }

        internal void Acquire(Mesh clone)
        {
            if (clone == null) return;
            _users.TryGetValue(clone, out int n);
            _users[clone] = n + 1;
        }

        internal void Release(Mesh clone)
        {
            if (clone == null || !_users.TryGetValue(clone, out int n)) return;
            if (n <= 1) _users.Remove(clone);
            else _users[clone] = n - 1;
        }

        /// <summary>The shape a copy carries, for things that must follow the bag's surface.</summary>
        internal bool TryGetShape(Mesh clone, out EmptyShape shape)
        {
            shape = null;
            return clone != null && _shapes.TryGetValue(clone, out shape);
        }

        /// <summary>Blend shape indices of the variation shapes on a copy (empty if it has none).</summary>
        internal int[] VariationIndicesOf(Mesh clone)
        {
            if (clone != null)
                foreach (var entry in _entries.Values)
                    if (entry.Clone == clone) return entry.VariationIndices;
            return NoVariations;
        }

        private static readonly int[] NoVariations = new int[0];

        /// <summary>The index of our blend shape on a copy, or -1.</summary>
        internal int ShapeIndexOf(Mesh clone)
        {
            if (clone == null) return -1;
            foreach (var entry in _entries.Values)
                if (entry.Clone == clone) return entry.ShapeIndex;
            return clone.GetBlendShapeIndex(ShapeName);
        }

        internal bool IsOurs(Mesh mesh)
        {
            if (mesh == null) return false;
            foreach (var entry in _entries.Values)
                if (entry.Clone == mesh) return true;
            return _retired.Contains(mesh);
        }

        private void Retire(Mesh clone) => _retired.Add(clone);

        /// <summary>
        /// Destroys copies nobody shows: replaced ones, and those of vanilla meshes that were unloaded
        /// with their bundle (between raids), so nothing builds up over a session.
        /// </summary>
        private void Sweep()
        {
            for (int i = _retired.Count - 1; i >= 0; i--)
            {
                if (_users.ContainsKey(_retired[i])) continue;
                _shapes.Remove(_retired[i]);
                if (_retired[i] != null) Object.Destroy(_retired[i]);
                _retired.RemoveAt(i);
            }
            List<Mesh> gone = null;
            foreach (var pair in _entries)
            {
                if (pair.Key != null || pair.Value.Build != null || pair.Value.Readback != null) continue;
                if (pair.Value.Readable != null) Object.Destroy(pair.Value.Readable);
                var clone = pair.Value.Clone;
                if (clone != null && _users.ContainsKey(clone)) continue;
                if (clone != null)
                {
                    _shapes.Remove(clone);
                    Object.Destroy(clone);
                }
                (gone ?? (gone = new List<Mesh>())).Add(pair.Key);
            }
            if (gone != null)
                foreach (var key in gone) _entries.Remove(key);
        }

        public void Dispose()
        {
            foreach (var entry in _entries.Values)
            {
                if (entry.Clone != null) Object.Destroy(entry.Clone);
                if (entry.Readable != null) Object.Destroy(entry.Readable);
            }
            foreach (var clone in _retired)
                if (clone != null) Object.Destroy(clone);
            _entries.Clear();
            _retired.Clear();
            _shapes.Clear();
            _users.Clear();
        }

        /// <summary>
        /// A readable mesh's data for the core. <paramref name="boneNames"/> null: a static (dropped)
        /// mesh, no bone data read. <paramref name="withUv"/>: also the first UV set (to line models up).
        /// </summary>
        internal static MeshInput ReadInput(Mesh mesh, string[] boneNames, bool withUv = false)
        {
            int n = mesh.vertexCount;
            var input = new MeshInput
            {
                Name = mesh.name,
                Positions = FromUnity(mesh.vertices),
                Triangles = mesh.triangles,
                BoneNames = boneNames,
            };
            var normals = mesh.normals;
            input.Normals = normals.Length == n ? FromUnity(normals) : new V3[n];
            var tangents = mesh.tangents;
            if (tangents.Length == n)
            {
                input.Tangents = new V3[n];
                for (int i = 0; i < n; i++) input.Tangents[i] = new V3(tangents[i].x, tangents[i].y, tangents[i].z);
            }
            if (withUv)
            {
                var uv = new List<Vector2>(n);
                mesh.GetUVs(0, uv);
                if (uv.Count == n)
                {
                    input.Uv = new float[n * 2];
                    for (int i = 0; i < n; i++) { input.Uv[i * 2] = uv[i].x; input.Uv[i * 2 + 1] = uv[i].y; }
                }
            }
            if (boneNames == null)
            {
                input.BoneIndices = new int[n * 4];
                input.BoneWeights = new float[n * 4];
                input.Bindposes = new float[0];
                input.BoneNames = new string[0];
                return input;
            }
            var weights = mesh.boneWeights;
            if (weights.Length != n) throw new InvalidOperationException("no bone weights");
            input.BoneIndices = new int[n * 4];
            input.BoneWeights = new float[n * 4];
            for (int i = 0; i < n; i++)
            {
                var w = weights[i];
                input.BoneIndices[i * 4] = w.boneIndex0; input.BoneWeights[i * 4] = w.weight0;
                input.BoneIndices[i * 4 + 1] = w.boneIndex1; input.BoneWeights[i * 4 + 1] = w.weight1;
                input.BoneIndices[i * 4 + 2] = w.boneIndex2; input.BoneWeights[i * 4 + 2] = w.weight2;
                input.BoneIndices[i * 4 + 3] = w.boneIndex3; input.BoneWeights[i * 4 + 3] = w.weight3;
            }
            var poses = mesh.bindposes;
            input.Bindposes = new float[poses.Length * 16];
            for (int b = 0; b < poses.Length; b++)
                for (int r = 0; r < 4; r++)
                    for (int c = 0; c < 4; c++)
                        input.Bindposes[b * 16 + r * 4 + c] = poses[b][r, c];
            if (boneNames == null || boneNames.Length != poses.Length)
                throw new InvalidOperationException($"{boneNames?.Length ?? 0} bone names for {poses.Length} bind poses");
            return input;
        }

        private static V3[] FromUnity(Vector3[] a)
        {
            var r = new V3[a.Length];
            for (int i = 0; i < a.Length; i++) r[i] = new V3(a[i].x, a[i].y, a[i].z);
            return r;
        }

        private static Vector3[] ToUnity(V3[] a)
        {
            var r = new Vector3[a.Length];
            for (int i = 0; i < a.Length; i++) r[i] = new Vector3(a[i].X, a[i].Y, a[i].Z);
            return r;
        }
    }
}
