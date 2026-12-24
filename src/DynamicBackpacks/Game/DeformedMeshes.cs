using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using DynamicBackpacks.Core;
using EFT.InventoryLogic;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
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
            /// <summary>For meshes without a CPU copy (every vanilla pack): the read from its bundle, then the readable rebuild.</summary>
            internal MeshRead Reading;
            /// <summary>Pack models whose bundles did not have it: a body's slot can briefly name another pack.</summary>
            internal HashSet<string> NotIn;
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

        // Keyed by native address (see PackTracker); entries hold their meshes, so no address is reused
        // while it is a key.
        private readonly Dictionary<IntPtr, Entry> _entries = new Dictionary<IntPtr, Entry>();
        private readonly Dictionary<IntPtr, int> _users = new Dictionary<IntPtr, int>();
        private readonly List<Mesh> _retired = new List<Mesh>();
        /// <summary>Every live copy, current and retired: its entry and the shape it carries.</summary>
        private readonly Dictionary<IntPtr, (Entry entry, EmptyShape shape)> _copies = new Dictionary<IntPtr, (Entry, EmptyShape)>();
        private bool _announced;
        private DeformProfile _profile;
        private int _generation;
        private float _nextSweep;

        internal int Count => _entries.Count;

        /// <summary>Goes up when a build finishes, fails or is asked for again: nothing to look at in between.</summary>
        internal int Version { get; private set; }

        internal DeformedMeshes(DeformProfile profile) => _profile = profile.Clone();

        /// <summary>New look: every mesh is rebuilt the next time it is asked for. Old copies stay on show until then.</summary>
        internal void SetProfile(DeformProfile profile)
        {
            _profile = profile.Clone();
            _generation++;
            Version++;
        }

        /// <summary>
        /// The deformable copy of <paramref name="source"/>. While a newer build is under way the
        /// previous copy is returned as Ready, so a settings change never flashes vanilla.
        /// </summary>
        /// <param name="pack">The pack the mesh belongs to: tells which bundle file it came from.</param>
        internal State Get(Mesh source, CompoundItem pack, string[] boneNames, out Mesh clone, out int shapeIndex, out int[] variations, out string info)
        {
            clone = null;
            shapeIndex = -1;
            variations = null;
            info = null;
            if (source == null) { info = "no mesh"; return State.Failed; }
            if (!_entries.TryGetValue(source.Pointer, out var entry)) _entries[source.Pointer] = entry = new Entry { Source = source };

            if (boneNames != null) entry.BoneNames = boneNames;
            if (entry.NotIn != null && entry.Reading == null && entry.Build == null && entry.FailedGeneration == _generation &&
                pack is not null && entry.NotIn.Add(pack.StringTemplateId)) entry.FailedGeneration = -1;
            if (entry.Generation != _generation && entry.Build == null && entry.Reading == null && entry.FailedGeneration != _generation) Start(entry, pack);

            // Pinned, but anything may destroy a mesh: build it again rather than wait for it forever.
            if (entry.Clone is not null && entry.Clone == null)
            {
                Forget(entry.Clone);
                entry.Clone = null;
                entry.Generation = -1;
                return State.Building;
            }

            info = entry.Failure ?? entry.Summary;
            if (entry.Clone is not null)
            {
                clone = entry.Clone;
                shapeIndex = entry.ShapeIndex;
                variations = entry.VariationIndices;
                return State.Ready;
            }
            return entry.FailedGeneration == _generation ? State.Failed : State.Building;
        }

        private void Start(Entry entry, CompoundItem pack)
        {
            var source = entry.Source;
            if (!source.isReadable && entry.Readable == null)
            {
                // No CPU copy: read it from its bundle on a worker thread. Tick comes back here when
                // the readable copy is ready.
                if (pack is not null) (entry.NotIn ?? (entry.NotIn = new HashSet<string>())).Add(pack.StringTemplateId);
                try { entry.Reading = new MeshRead(source, pack); }
                catch (Exception e) { Fail(entry, "could not look up its bundle: " + e.Message); }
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
            // The worker touches managed data only (Core has no Unity types): a thread IL2CPP doesn't
            // know may not make a single game or Unity call.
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
            Version++;
            Plugin.Log.LogWarning($"{(entry.Source != null ? entry.Source.name : "a pack mesh")} stays vanilla: {why}");
        }

        /// <summary>Main thread, every frame: finish builds, drop copies nobody needs.</summary>
        internal void Tick()
        {
            bool rebuilt = false;
            foreach (var entry in _entries.Values)
            {
                if (entry.Reading == null && entry.Build == null) continue;
                if (entry.Reading != null)
                {
                    var read = entry.Reading;
                    // One rebuild per frame: a new pack brings up to eight meshes at once.
                    if (entry.Source != null && (rebuilt || !read.Step())) continue;
                    rebuilt = true;
                    entry.Reading = null;
                    if (entry.Source == null) continue;     // unloaded meanwhile: Sweep drops the entry
                    var copy = read.Build(out var why);
                    if (copy == null)
                    {
                        Fail(entry, why);
                        continue;
                    }
                    entry.Readable = copy;
                    entry.NotIn = null;
                    Plugin.Verbose($"{entry.Source.name}: read from its bundle ({copy.vertexCount} vertices)");
                    Start(entry, null);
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
            MeshFiles.Sweep(now);
            Sweep();
        }

        private void Finish(Entry entry, Built built)
        {
            var source = entry.Source;
            var clone = MeshPins.Keep(Copy(entry.Readable != null ? entry.Readable : source));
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

            if (entry.Clone is not null) _retired.Add(entry.Clone);
            entry.Clone = clone;
            entry.ShapeIndex = index;
            entry.VariationIndices = variations;
            _copies[clone.Pointer] = (entry, built.Shape);
            Version++;
            entry.Generation = entry.BuildGeneration;
            entry.Failure = null;
            entry.Summary = built.Shape.Summary;
            if (!_announced)
            {
                // Once per session, verbose or not: the one line that shows shaping works on this game version.
                _announced = true;
                Plugin.Log.LogInfo($"First pack shaped: {built.Shape.Summary}, {(source.isReadable ? "readable mesh" : "read from its bundle")}, {built.Milliseconds:0} ms on a worker thread");
            }
            Plugin.Verbose($"Built {built.Shape.Summary} in {built.Milliseconds:0.0} ms");
        }

        /// <summary>A copy of a mesh. The non-generic Instantiate: always compiled into the game.</summary>
        internal static Mesh Copy(Mesh mesh) => Object.Instantiate(mesh.Cast<Object>()).Cast<Mesh>();

        internal void Acquire(Mesh clone)
        {
            if (clone is null) return;
            _users.TryGetValue(clone.Pointer, out int n);
            _users[clone.Pointer] = n + 1;
        }

        internal void Release(Mesh clone)
        {
            if (clone is null || !_users.TryGetValue(clone.Pointer, out int n)) return;
            if (n <= 1) _users.Remove(clone.Pointer);
            else _users[clone.Pointer] = n - 1;
        }

        /// <summary>The shape a copy carries, for things that must follow the bag's surface.</summary>
        internal bool TryGetShape(Mesh clone, out EmptyShape shape)
        {
            shape = null;
            if (clone is null || !_copies.TryGetValue(clone.Pointer, out var copy)) return false;
            shape = copy.shape;
            return shape != null;
        }

        /// <summary>Blend shape indices of the variation shapes on a copy (empty if it has none).</summary>
        internal int[] VariationIndicesOf(Mesh clone) =>
            clone is not null && _copies.TryGetValue(clone.Pointer, out var copy) ? copy.entry.VariationIndices : NoVariations;

        private static readonly int[] NoVariations = new int[0];

        /// <summary>The index of our blend shape on a copy, or -1.</summary>
        internal int ShapeIndexOf(Mesh clone) =>
            clone is not null && _copies.TryGetValue(clone.Pointer, out var copy) ? copy.entry.ShapeIndex : -1;

        internal bool IsOurs(Mesh mesh) => mesh is not null && _copies.ContainsKey(mesh.Pointer);

        /// <summary>A copy that is gone or about to be: its address may mean another mesh from now on.</summary>
        private void Forget(Mesh clone)
        {
            _copies.Remove(clone.Pointer);
            _users.Remove(clone.Pointer);
        }

        private void Discard(Mesh clone)
        {
            Forget(clone);
            if (clone != null) Object.Destroy(clone);
        }

        /// <summary>
        /// Destroys copies nobody shows: replaced ones, and those of vanilla meshes that were unloaded
        /// with their bundle (between raids), so nothing builds up over a session.
        /// </summary>
        private void Sweep()
        {
            for (int i = _retired.Count - 1; i >= 0; i--)
            {
                if (_users.ContainsKey(_retired[i].Pointer)) continue;
                Discard(_retired[i]);
                _retired.RemoveAt(i);
            }
            List<IntPtr> gone = null;
            foreach (var pair in _entries)
            {
                if (pair.Value.Source != null || pair.Value.Build != null || pair.Value.Reading != null) continue;
                var clone = pair.Value.Clone;
                if (clone is not null && _users.ContainsKey(clone.Pointer)) continue;
                if (pair.Value.Readable != null) Object.Destroy(pair.Value.Readable);
                if (clone is not null) Discard(clone);
                (gone ?? (gone = new List<IntPtr>())).Add(pair.Key);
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
            _copies.Clear();
            _users.Clear();
            MeshFiles.Clear();
        }

        /// <summary>
        /// A readable mesh's data for the core. <paramref name="boneNames"/> null: a static (dropped)
        /// mesh, no bone data read. <paramref name="withUv"/>: also the first UV set (to line models up).
        /// </summary>
        internal static MeshInput ReadInput(Mesh mesh, string[] boneNames, bool withUv = false)
        {
            // Each array property is one native copy; the elements are then read straight from its
            // memory through a span, and only fields are touched (Unity's own struct members are native calls).
            int n = mesh.vertexCount;
            var input = new MeshInput
            {
                Name = mesh.name,
                Positions = FromUnity(mesh.vertices),
                Triangles = mesh.triangles.AsSpan().ToArray(),
                BoneNames = boneNames,
            };
            if (input.Positions.Length != n) throw new InvalidOperationException($"{input.Positions.Length} positions for {n} vertices");
            var normals = mesh.normals;
            input.Normals = normals != null && normals.Length == n ? FromUnity(normals) : new V3[n];
            var tangentArray = mesh.tangents;
            if (tangentArray != null && tangentArray.Length == n)
            {
                var tangents = tangentArray.AsSpan();
                input.Tangents = new V3[n];
                for (int i = 0; i < n; i++) input.Tangents[i] = new V3(tangents[i].x, tangents[i].y, tangents[i].z);
                GC.KeepAlive(tangentArray);
            }
            if (withUv)
            {
                var uvArray = mesh.uv;
                if (uvArray != null && uvArray.Length == n)
                {
                    var uv = uvArray.AsSpan();
                    input.Uv = new float[n * 2];
                    for (int i = 0; i < n; i++) { input.Uv[i * 2] = uv[i].x; input.Uv[i * 2 + 1] = uv[i].y; }
                    GC.KeepAlive(uvArray);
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
            var weightArray = mesh.boneWeights;
            if (weightArray == null || weightArray.Length != n) throw new InvalidOperationException("no bone weights");
            var weights = weightArray.AsSpan();
            input.BoneIndices = new int[n * 4];
            input.BoneWeights = new float[n * 4];
            for (int i = 0; i < n; i++)
            {
                ref var w = ref weights[i];
                input.BoneIndices[i * 4] = w.m_BoneIndex0; input.BoneWeights[i * 4] = w.m_Weight0;
                input.BoneIndices[i * 4 + 1] = w.m_BoneIndex1; input.BoneWeights[i * 4 + 1] = w.m_Weight1;
                input.BoneIndices[i * 4 + 2] = w.m_BoneIndex2; input.BoneWeights[i * 4 + 2] = w.m_Weight2;
                input.BoneIndices[i * 4 + 3] = w.m_BoneIndex3; input.BoneWeights[i * 4 + 3] = w.m_Weight3;
            }
            GC.KeepAlive(weightArray);
            var poses = mesh.bindposes;
            input.Bindposes = new float[poses.Length * 16];
            for (int b = 0; b < poses.Length; b++)
            {
                var m = poses[b];
                int o = b * 16;     // row by row
                var into = input.Bindposes;
                into[o] = m.m00; into[o + 1] = m.m01; into[o + 2] = m.m02; into[o + 3] = m.m03;
                into[o + 4] = m.m10; into[o + 5] = m.m11; into[o + 6] = m.m12; into[o + 7] = m.m13;
                into[o + 8] = m.m20; into[o + 9] = m.m21; into[o + 10] = m.m22; into[o + 11] = m.m23;
                into[o + 12] = m.m30; into[o + 13] = m.m31; into[o + 14] = m.m32; into[o + 15] = m.m33;
            }
            if (boneNames == null || boneNames.Length != poses.Length)
                throw new InvalidOperationException($"{boneNames?.Length ?? 0} bone names for {poses.Length} bind poses");
            return input;
        }

        private static V3[] FromUnity(Il2CppStructArray<Vector3> array)
        {
            var a = array.AsSpan();
            var r = new V3[a.Length];
            for (int i = 0; i < r.Length; i++) r[i] = new V3(a[i].x, a[i].y, a[i].z);
            GC.KeepAlive(array);
            return r;
        }

        /// <summary>An IL2CPP array filled in place: passing a C# array would copy it once more.</summary>
        internal static Il2CppStructArray<Vector3> ToUnity(V3[] a)
        {
            var r = new Il2CppStructArray<Vector3>(a.Length);
            var to = r.AsSpan();
            for (int i = 0; i < a.Length; i++)
            {
                to[i].x = a[i].X;
                to[i].y = a[i].Y;
                to[i].z = a[i].Z;
            }
            return r;
        }
    }
}
