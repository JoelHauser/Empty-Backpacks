using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using DynamicBackpacks.Core;
using EFT.Interactive;
using EFT.InventoryLogic;
using EFT.Visual;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DynamicBackpacks.Game
{
    /// <summary>
    /// Packs lying in the world: dropped by anyone, or spawned as loot.
    /// <para>
    /// A pack's prefab holds both models (<see cref="DressItem"/>: <c>LootPrefab</c> and
    /// <c>DressPrefab</c>, one switched off), so even a pack nobody ever wore carries its worn
    /// model. The worn model gives the bag's axes; the dropped model is lined up with it by
    /// matching texture coordinates (<see cref="Registration"/>), then gets the same empty and
    /// variety shapes. All dropped meshes of a pack (LODs, shadow-only meshes) share one space.
    /// </para>
    /// <para>
    /// Dropped models are static meshes, which have no blend shapes, so the state is baked into a
    /// mesh. Baked meshes are shared by every dropped pack in the same state (every empty Pilgrim
    /// lying around shows one mesh) and refcounted. The collider is never touched, so loot physics
    /// and interaction stay vanilla. A pack lying face down is shifted so its front stays on the
    /// ground instead of collapsing up off it.
    /// </para>
    /// </summary>
    internal sealed class DroppedPacks : IDisposable
    {
        /// <summary>Shapes for one pack model's dropped meshes, built once.</summary>
        internal sealed class Kind
        {
            internal Mesh WornSource;
            internal string[] BoneNames;
            internal Mesh[] Sources;                       // dropped meshes (renderers), lod0 first
            internal readonly Dictionary<Mesh, Mesh> Readable = new Dictionary<Mesh, Mesh>();   // GPU copies we own
            internal readonly List<GpuMeshCopy> Reading = new List<GpuMeshCopy>();
            internal readonly List<Mesh> ReadingFor = new List<Mesh>();
            internal Task<Dictionary<Mesh, EmptyShape>> Build;
            internal Dictionary<Mesh, EmptyShape> Shapes;
            internal string Failure;
            internal float FaceDownShift;                  // metres along -Back that keeps the front on the ground, at full emptiness
        }

        /// <summary>One baked state of one dropped mesh.</summary>
        private sealed class Baked
        {
            internal Mesh Mesh;
            internal int Users;
            internal float Unused = -1f;
        }

        /// <summary>One pack lying in the world.</summary>
        internal sealed class Dropped
        {
            internal LootItem Loot;
            internal CompoundItem Pack;
            internal Kind Kind;
            internal MeshFilter[] Filters;
            internal Mesh[] Originals;
            internal string[] Keys;
            internal string State = "waiting";
            internal string Applied;
            internal float NextCheck;
            internal bool FaceDown;
            internal Transform Space;
        }

        private readonly Dictionary<Mesh, Kind> _kinds = new Dictionary<Mesh, Kind>();
        private readonly Dictionary<string, Baked> _baked = new Dictionary<string, Baked>();
        private readonly List<Dropped> _dropped = new List<Dropped>();
        private DeformProfile _profile;
        private float _nextSweep;

        private readonly Action<CompoundItem> _bind, _unbind;

        /// <param name="bind">Called when a pack starts lying in the world (the tracker measures it and watches its grids).</param>
        /// <param name="unbind">Called when it stops.</param>
        internal DroppedPacks(DeformProfile profile, Action<CompoundItem> bind, Action<CompoundItem> unbind)
        {
            _profile = profile.Clone();
            _bind = bind;
            _unbind = unbind;
        }

        internal IReadOnlyList<Dropped> All => _dropped;

        internal void SetProfile(DeformProfile profile)
        {
            _profile = profile.Clone();
            foreach (var d in _dropped) Restore(d);
            _kinds.Clear();
            foreach (var b in _baked.Values) if (b.Mesh != null) Object.Destroy(b.Mesh);
            _baked.Clear();
        }

        internal void Track(LootItem loot)
        {
            if (loot == null || !(loot.Item is CompoundItem pack) || !(pack.Template is BackpackTemplate) || pack.Grids == null || pack.Grids.Length == 0) return;
            var dress = loot.GetComponentInChildren<DressItem>(true);
            if (dress == null || dress.LootPrefab == null || dress.DressPrefab == null) return;

            Forget(loot);
            var filters = new List<MeshFilter>();
            foreach (var f in dress.LootPrefab.GetComponentsInChildren<MeshFilter>(true))
                if (f.sharedMesh != null && f.GetComponent<MeshRenderer>() != null) filters.Add(f);
            if (filters.Count == 0) return;
            // Largest non-shadow mesh first: it is the one lined up with the worn model.
            filters.Sort((a, b) =>
            {
                bool sa = a.GetComponent<MeshRenderer>().shadowCastingMode == UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
                bool sb = b.GetComponent<MeshRenderer>().shadowCastingMode == UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
                if (sa != sb) return sa ? 1 : -1;
                return b.sharedMesh.vertexCount.CompareTo(a.sharedMesh.vertexCount);
            });
            var d = new Dropped
            {
                Loot = loot,
                Pack = pack,
                Filters = filters.ToArray(),
                Originals = filters.ConvertAll(f => f.sharedMesh).ToArray(),
                Keys = new string[filters.Count],
                Space = dress.LootPrefab.transform,
            };
            d.Kind = KindFor(dress, d.Originals);
            _dropped.Add(d);
            _bind(pack);
            Plugin.Verbose($"Tracking dropped {pack.StringTemplateId} ({d.Originals[0].name}, {d.Filters.Length} meshes)");
        }

        internal void Forget(LootItem loot)
        {
            for (int i = _dropped.Count - 1; i >= 0; i--)
                if (_dropped[i].Loot == loot) Remove(i);
        }

        private Kind KindFor(DressItem dress, Mesh[] sources)
        {
            if (_kinds.TryGetValue(sources[0], out var kind)) return kind;
            kind = new Kind { Sources = sources };
            _kinds[sources[0]] = kind;
            // The worn model: the LOD with the most vertices; a BackpackSkin's vanilla "Body" mesh, or a
            // plain skin's own mesh (Sanitar medbag, belt bag).
            Mesh bestMesh = null;
            Diz.Skinning.Skin bestSkin = null;
            foreach (var skin in dress.DressPrefab.GetComponentsInChildren<Diz.Skinning.AbstractSkin>(true))
            {
                Mesh m;
                Diz.Skinning.Skin bones;
                if (skin is BackpackSkin b) { m = b.Data.Body; bones = b.Skin; }
                // A BackpackSkin's own inner Skin sits on the same object: only lone plain skins count here.
                else if (skin is Diz.Skinning.Skin plain && skin.GetComponent<BackpackSkin>() == null)
                {
                    m = plain.SkinnedMeshRenderer != null ? plain.SkinnedMeshRenderer.sharedMesh : null;
                    bones = plain;
                }
                else continue;
                if (m != null && (bestMesh == null || m.vertexCount > bestMesh.vertexCount)) { bestMesh = m; bestSkin = bones; }
            }
            if (bestMesh == null) kind.Failure = "no worn model in the prefab";
            else
            {
                kind.WornSource = bestMesh;
                kind.BoneNames = WornPack.BoneNamesOf(bestSkin);
            }
            return kind;
        }

        // ---- per frame ---------------------------------------------------------------------

        /// <summary>Applies <paramref name="state"/> (fullness, variety) to every dropped pack; work only when something changed.</summary>
        internal void Tick(Func<CompoundItem, (float emptiness, float[] variety, bool known)> state, bool enabled)
        {
            float now = Time.unscaledTime;
            foreach (var kind in _kinds.Values) Advance(kind);
            for (int i = _dropped.Count - 1; i >= 0; i--)
            {
                var d = _dropped[i];
                try
                {
                    if (d.Loot == null || d.Filters[0] == null)
                    {
                        Remove(i);
                        continue;
                    }
                    if (!enabled)
                    {
                        Restore(d);
                        d.State = "off";
                        continue;
                    }
                    if (d.Kind.Failure != null) { d.State = "vanilla: " + d.Kind.Failure; continue; }
                    if (d.Kind.Shapes == null) { d.State = "building"; continue; }
                    var (e, variety, known) = state(d.Pack);
                    if (!known) continue;
                    // Which way it lies changes rarely (it settles after a drop): check once a second.
                    if (now >= d.NextCheck)
                    {
                        d.NextCheck = now + 1f;
                        d.FaceDown = FacingDown(d);
                    }
                    Apply(d, e, variety);
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogError($"Dropped pack {d.Pack?.StringTemplateId}: {ex}");
                    Remove(i);
                }
            }
            if (now >= _nextSweep)
            {
                _nextSweep = now + 5f;
                Sweep(now);
            }
        }

        /// <summary>
        /// Lying on its front: Back (from the wearer's side toward the outer face) points down. The
        /// collapse would then lift the outer face off the ground, so the bake shifts it back down.
        /// </summary>
        private static bool FacingDown(Dropped d)
        {
            var shape = d.Kind.Shapes[d.Kind.Sources[0]];
            var back = d.Space.TransformDirection(new Vector3(shape.Frame.Back.X, shape.Frame.Back.Y, shape.Frame.Back.Z));
            return back.y < -0.6f * back.magnitude;
        }

        private void Apply(Dropped d, float e, float[] variety)
        {
            // Quantized so packs in the same state share one baked mesh; fine enough not to be seen.
            int qe = Mathf.RoundToInt(e * 40f);
            var key = new System.Text.StringBuilder().Append(qe).Append(d.FaceDown ? "d" : "u");
            var q = new int[variety?.Length ?? 0];
            for (int i = 0; i < q.Length; i++)
            {
                q[i] = Mathf.RoundToInt(variety[i] * 10f);
                key.Append(',').Append(q[i]);
            }
            string state = key.ToString();
            if (state == d.Applied) return;

            bool vanilla = qe == 0 && Array.TrueForAll(q, x => x == 0);
            for (int i = 0; i < d.Filters.Length; i++)
            {
                var source = d.Originals[i];
                Release(d.Keys[i]);
                d.Keys[i] = null;
                if (vanilla || !d.Kind.Shapes.TryGetValue(source, out var shape))
                {
                    d.Filters[i].sharedMesh = source;
                    continue;
                }
                string bakedKey = source.GetInstanceID() + ":" + state;
                if (!_baked.TryGetValue(bakedKey, out var baked) || baked.Mesh == null)
                {
                    var b = Bake(d.Kind, source, shape, qe / 40f, q, d.FaceDown);
                    if (b == null) { d.Filters[i].sharedMesh = source; continue; }
                    _baked[bakedKey] = baked = new Baked { Mesh = b };
                }
                baked.Users++;
                baked.Unused = -1f;
                d.Keys[i] = bakedKey;
                d.Filters[i].sharedMesh = baked.Mesh;
            }
            d.Applied = state;
            d.State = vanilla ? "full (vanilla mesh)" : $"emptiness {qe / 40f:0.00}{(d.FaceDown ? ", lying face down" : "")}";
        }

        private Mesh Bake(Kind kind, Mesh source, EmptyShape shape, float e, int[] variety, bool faceDown)
        {
            var baseMesh = kind.Readable.TryGetValue(source, out var r) ? r : source;
            if (!baseMesh.isReadable) return null;
            var mesh = Object.Instantiate(baseMesh);
            mesh.name = source.name + " (DynamicBackpacks dropped)";
            var v = mesh.vertices;
            var n = mesh.normals;
            var t = mesh.tangents;
            bool hasN = n.Length == v.Length, hasT = t.Length == v.Length;
            var shift = faceDown ? shape.Frame.Back * (kind.FaceDownShift * e) : V3.Zero;
            for (int i = 0; i < v.Length; i++)
            {
                var dp = Deformer.EmptyDelta(shape, e, i) - shift;
                var dn = EmptyNormal(shape, e, i);
                var dt = EmptyTangent(shape, e, i);
                for (int k = 0; k < variety.Length && k < shape.Variations.Length; k++)
                {
                    if (variety[k] == 0) continue;
                    float w = variety[k] / 10f;
                    dp += shape.Variations[k].DeltaPositions[i] * w;
                    dn += shape.Variations[k].DeltaNormals[i] * w;
                    dt += shape.Variations[k].DeltaTangents[i] * w;
                }
                v[i] += new Vector3(dp.X, dp.Y, dp.Z);
                if (hasN) n[i] = (n[i] + new Vector3(dn.X, dn.Y, dn.Z)).normalized;
                if (hasT)
                {
                    var tt = new Vector3(t[i].x + dt.X, t[i].y + dt.Y, t[i].z + dt.Z).normalized;
                    t[i] = new Vector4(tt.x, tt.y, tt.z, t[i].w);
                }
            }
            mesh.vertices = v;
            if (hasN) mesh.normals = n;
            if (hasT) mesh.tangents = t;
            mesh.bounds = source.bounds;
            mesh.UploadMeshData(false);
            return mesh;
        }

        private static V3 EmptyNormal(EmptyShape s, float e, int i) => Interp(s, e, f => f.DeltaNormals[i]);
        private static V3 EmptyTangent(EmptyShape s, float e, int i) => Interp(s, e, f => f.DeltaTangents[i]);

        private static V3 Interp(EmptyShape s, float e, Func<ShapeFrame, V3> pick)
        {
            if (e <= 0f) return V3.Zero;
            float lastE = 0f;
            V3 last = V3.Zero;
            foreach (var f in s.Frames)
            {
                var d = pick(f);
                if (e <= f.Emptiness) return last + (d - last) * ((e - lastE) / (f.Emptiness - lastE));
                lastE = f.Emptiness;
                last = d;
            }
            return last;
        }

        private void Release(string key)
        {
            if (key != null && _baked.TryGetValue(key, out var b) && --b.Users <= 0)
            {
                b.Users = 0;
                b.Unused = Time.unscaledTime;
            }
        }

        private void Remove(int i)
        {
            var d = _dropped[i];
            Restore(d);
            _dropped.RemoveAt(i);
            _unbind(d.Pack);
        }

        private void Restore(Dropped d)
        {
            for (int i = 0; i < d.Filters.Length; i++)
            {
                if (d.Filters[i] != null) d.Filters[i].sharedMesh = d.Originals[i];
                Release(d.Keys[i]);
                d.Keys[i] = null;
            }
            d.Applied = null;
        }

        /// <summary>Baked meshes nobody shows for 10 s go; so do shapes of models unloaded between raids.</summary>
        private void Sweep(float now)
        {
            List<string> gone = null;
            foreach (var pair in _baked)
                if (pair.Value.Users <= 0 && pair.Value.Unused >= 0f && now - pair.Value.Unused > 10f)
                    (gone ?? (gone = new List<string>())).Add(pair.Key);
            if (gone != null)
                foreach (var k in gone)
                {
                    if (_baked[k].Mesh != null) Object.Destroy(_baked[k].Mesh);
                    _baked.Remove(k);
                }
            List<Mesh> dead = null;
            foreach (var pair in _kinds)
                if (pair.Key == null && pair.Value.Build == null && pair.Value.Reading.Count == 0)
                    (dead ?? (dead = new List<Mesh>())).Add(pair.Key);
            if (dead != null)
                foreach (var k in dead)
                {
                    foreach (var m in _kinds[k].Readable.Values) if (m != null) Object.Destroy(m);
                    _kinds.Remove(k);
                }
        }

        // ---- building a kind ----------------------------------------------------------------

        private void Advance(Kind kind)
        {
            if (kind.Failure != null || kind.Shapes != null) return;
            if (kind.Build != null)
            {
                if (!kind.Build.IsCompleted) return;
                var task = kind.Build;
                kind.Build = null;
                if (task.IsFaulted) kind.Failure = "build failed: " + task.Exception?.GetBaseException().Message;
                else if (task.Result == null || task.Result.Count == 0) kind.Failure = "could not line the dropped model up with the worn one";
                else
                {
                    kind.Shapes = task.Result;
                    Plugin.Verbose($"Dropped model {kind.Sources[0].name}: {kind.Shapes.Count} meshes shaped");
                }
                if (kind.Failure != null) Plugin.Verbose($"Dropped model {kind.Sources[0].name}: {kind.Failure}");
                return;
            }
            // Meshes without a CPU copy are read back from the graphics card first.
            for (int i = kind.Reading.Count - 1; i >= 0; i--)
            {
                var read = kind.Reading[i];
                if (read.Failure == null && !read.Done) return;
                var copy = read.Build(out var why);
                if (copy == null)
                {
                    kind.Failure = why;
                    return;
                }
                kind.Readable[kind.ReadingFor[i]] = copy;
                kind.Reading.RemoveAt(i);
                kind.ReadingFor.RemoveAt(i);
            }
            var needed = new List<Mesh>(kind.Sources) { kind.WornSource };
            foreach (var m in needed)
                if (m != null && !m.isReadable && !kind.Readable.ContainsKey(m) && !kind.ReadingFor.Contains(m))
                {
                    kind.Reading.Add(new GpuMeshCopy(m));
                    kind.ReadingFor.Add(m);
                }
            if (kind.Reading.Count > 0) return;
            Start(kind);
        }

        private void Start(Kind kind)
        {
            Mesh R(Mesh m) => kind.Readable.TryGetValue(m, out var c) ? c : m;
            MeshInput worn;
            var dropped = new List<(Mesh source, MeshInput input)>();
            try
            {
                worn = DeformedMeshes.ReadInput(R(kind.WornSource), kind.BoneNames, withUv: true);
                foreach (var s in kind.Sources)
                    if (s != null && dropped.TrueForAll(x => x.source != s))
                        dropped.Add((s, DeformedMeshes.ReadInput(R(s), null, withUv: true)));
            }
            catch (Exception e)
            {
                kind.Failure = "could not read the models: " + e.Message;
                return;
            }
            var profile = _profile.Clone();
            kind.Build = Task.Run(() =>
            {
                var result = new Dictionary<Mesh, EmptyShape>();
                if (!Deformer.TryBuild(worn, profile, Deformer.DefaultFrames, out var wornShape, out _)) return result;
                // Line up the main dropped mesh; the rest share its space.
                if (!Registration.TryByUv(worn, dropped[0].input, out var r, out var t, out _, out _)) return result;
                if (!PackFrame.TryForDropped(wornShape.Frame, r, t, dropped[0].input.Positions, out var frame, out _)) return result;
                foreach (var (source, input) in dropped)
                    if (Deformer.TryBuildDropped(input, frame, profile, Deformer.DefaultFrames, out var shape, out _))
                        result[source] = shape;
                // How far the outer face moves in at full emptiness: a face-down pack shifts by it.
                if (result.TryGetValue(dropped[0].source, out var main))
                {
                    float sum = 0f;
                    int count = 0;
                    var last = main.Frames[main.Frames.Length - 1].DeltaPositions;
                    for (int i = 0; i < last.Length; i++)
                    {
                        float tt = (main.Frame.ToFrame(dropped[0].input.Positions[i]).Z - frame.PanelW) / frame.Depth;
                        if (tt < 0.9f) continue;
                        sum += V3.Dot(last[i], frame.Back);
                        count++;
                    }
                    kind.FaceDownShift = count > 0 ? sum / count : 0f;
                }
                return result;
            });
        }

        public void Dispose()
        {
            for (int i = _dropped.Count - 1; i >= 0; i--) Remove(i);
            foreach (var b in _baked.Values) if (b.Mesh != null) Object.Destroy(b.Mesh);
            _baked.Clear();
            foreach (var k in _kinds.Values)
                foreach (var m in k.Readable.Values) if (m != null) Object.Destroy(m);
            _kinds.Clear();
        }
    }
}
