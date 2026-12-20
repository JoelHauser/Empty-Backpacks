using System.Collections.Generic;
using Diz.Skinning;
using EFT;
using EFT.InventoryLogic;
using EFT.Visual;
using UnityEngine;

namespace DynamicBackpacks.Game
{
    /// <summary>Who wears a pack, for the per-kind switches.</summary>
    internal enum Wearer { You, Bot, Preview }

    /// <summary>
    /// One LOD of one pack on one body (players, bots, bodies and the inventory preview). Nearly
    /// every pack is dressed through <see cref="BackpackSkin"/> (below); two (the Sanitar medbag and
    /// the belt bag) use a plain <see cref="Diz.Skinning.Skin"/> with one mesh, which is simply
    /// swapped on the renderer.
    /// <para>
    /// The game shows one of four meshes depending on whether the wearer has armour and a rig
    /// (BackpackSkinData Body / Armor / Vest / ArmorVest), switching through a binding that writes
    /// <c>SkinnedMeshRenderer.sharedMesh</c> from this skin's own <c>Data</c>. So the four meshes in
    /// <c>Data</c> are swapped for their deformable copies, and the binding keeps working, now
    /// choosing between copies. <c>Data</c> is a struct held per instance, so nothing shared
    /// changes; <see cref="Restore"/> puts the originals back.
    /// </para>
    /// </summary>
    internal sealed class WornPack
    {
        internal readonly AbstractSkin Skin;
        private readonly BackpackSkin _backpack;
        private readonly Mesh _plainOriginal;
        internal readonly PlayerBody Body;
        internal readonly Wearer Wearer;
        internal CompoundItem Pack;

        private readonly SkinnedMeshRenderer _renderer;
        private readonly BackpackSkinData _original;
        private readonly string[] _boneNames;
        private readonly Dictionary<Mesh, Mesh> _cloneOf = new Dictionary<Mesh, Mesh>();
        private readonly Dictionary<Mesh, int> _shapeOf = new Dictionary<Mesh, int>();
        private readonly Dictionary<Mesh, int[]> _variationsOf = new Dictionary<Mesh, int[]>();
        private readonly float[] _shownVariety = new float[Core.Variety.Count];
        private bool _applied;
        private Mesh _shownMesh;
        private float _shownWeight = -1f;

        /// <summary>Emptiness on show now (0 full, 1 empty), moving toward <see cref="Target"/>.</summary>
        internal float Current;
        internal float Target;
        /// <summary>Variation weights on show and wanted (see <see cref="Core.Variety"/>).</summary>
        internal readonly float[] CurrentVariety = new float[Core.Variety.Count];
        internal float[] TargetVariety = new float[Core.Variety.Count];
        internal bool Snap = true;
        internal string State { get; private set; } = "waiting";

        /// <summary>Sets the state; logged (verbose) only when it changes.</summary>
        internal void SetState(string state)
        {
            if (state == State) return;
            State = state;
            Plugin.Verbose($"{this}: {state}");
        }

        internal WornPack(AbstractSkin skin, PlayerBody body, Wearer wearer)
        {
            Skin = skin;
            Body = body;
            Wearer = wearer;
            _renderer = skin.SkinnedMeshRenderer;
            _backpack = skin as BackpackSkin;
            if (_backpack != null)
            {
                _original = _backpack.Data;
                _boneNames = BoneNames(_backpack.Skin);
            }
            else
            {
                _plainOriginal = _renderer != null ? _renderer.sharedMesh : null;
                _boneNames = BoneNames(skin as Diz.Skinning.Skin);
            }
        }

        internal bool Alive => Skin != null && _renderer != null && Body != null;

        internal bool Applied => _applied;

        /// <summary>The pack item this model shows, read from the body's backpack slot.</summary>
        internal CompoundItem ResolvePack()
        {
            if (Body == null || !Body.SlotViews.TryGetByKey(EquipmentSlot.Backpack, out var view) || view == null) return null;
            return view.ContainedItem?.Value as CompoundItem;
        }

        /// <summary>
        /// Builds (or picks up) the copies of all four meshes and swaps them in once every one is
        /// ready, so switching armour or rig later never shows a vanilla mesh.
        /// </summary>
        internal void Prepare(DeformedMeshes meshes)
        {
            bool ready = true;
            string failed = null;
            bool changed = false;
            foreach (var source in Variants())
            {
                var state = meshes.Get(source, _boneNames, out var clone, out int index, out var variations, out var info);
                if (state == DeformedMeshes.State.Failed && clone == null)
                {
                    failed = info;
                    continue;
                }
                if (state != DeformedMeshes.State.Ready)
                {
                    ready = false;
                    continue;
                }
                if (!_cloneOf.TryGetValue(source, out var had) || had != clone)
                {
                    changed = true;
                    if (had != null) meshes.Release(had);
                    meshes.Acquire(clone);
                    _cloneOf[source] = clone;
                    _shapeOf[clone] = index;
                    _variationsOf[clone] = variations ?? new int[0];
                }
            }
            if (failed != null)
            {
                SetState("vanilla: " + failed);
                if (_applied) Restore(meshes);
                return;
            }
            if (!ready)
            {
                if (!_applied) SetState("building");
                return;
            }
            if (changed || !_applied) Apply();
        }

        private IEnumerable<Mesh> Variants()
        {
            var seen = new HashSet<Mesh>();
            var all = _backpack != null ? new[] { _original.Body, _original.Armor, _original.Vest, _original.ArmorVest } : new[] { _plainOriginal };
            foreach (var m in all)
                if (m != null && seen.Add(m)) yield return m;
        }

        private Mesh CloneOf(Mesh source) => source != null && _cloneOf.TryGetValue(source, out var c) ? c : source;

        private void Apply()
        {
            if (_backpack != null)
                _backpack.Data = new BackpackSkinData
                {
                    Body = CloneOf(_original.Body),
                    Armor = CloneOf(_original.Armor),
                    Vest = CloneOf(_original.Vest),
                    ArmorVest = CloneOf(_original.ArmorVest),
                };
            // The binding already chose a vanilla mesh; show its copy now.
            var shown = _renderer.sharedMesh;
            if (shown != null && _cloneOf.TryGetValue(shown, out var copy)) _renderer.sharedMesh = copy;
            else if (shown != null && !_shapeOf.ContainsKey(shown))
            {
                // Something else put its own mesh here: leave it alone.
                SetState("vanilla: renderer shows a mesh that is not one of this pack's");
                return;
            }
            _applied = true;
            _shownMesh = null;
            SetState("deformable");
        }

        /// <summary>Puts the vanilla meshes back. Safe to call more than once.</summary>
        internal void Restore(DeformedMeshes meshes)
        {
            if (_backpack != null) _backpack.Data = _original;
            if (_renderer != null)
            {
                var shown = _renderer.sharedMesh;
                foreach (var pair in _cloneOf)
                    if (pair.Value == shown) _renderer.sharedMesh = pair.Key;
            }
            foreach (var clone in _cloneOf.Values) meshes.Release(clone);
            _cloneOf.Clear();
            _shapeOf.Clear();
            _variationsOf.Clear();
            _applied = false;
            _shownMesh = null;
            _shownWeight = -1f;
        }

        /// <summary>Every frame while applied: eases toward the target and sets the weight if it changed.</summary>
        internal void Show(float deltaTime, float transition)
        {
            if (!_applied || _renderer == null) return;
            var mesh = _renderer.sharedMesh;
            if (mesh == null || !_shapeOf.TryGetValue(mesh, out int index)) return;

            // Exponential ease: quick at first, settles gently; about 95% there after 'transition'.
            float k = Snap || transition <= 0f ? 1f : 1f - Mathf.Exp(-3f * deltaTime / transition);
            Current = Ease(Current, Target, k);
            for (int i = 0; i < CurrentVariety.Length; i++)
                CurrentVariety[i] = Ease(CurrentVariety[i], i < TargetVariety.Length ? TargetVariety[i] : 0f, k);
            Snap = false;

            // A new mesh (armour or rig changed) starts at weight 0, so set everything again.
            bool fresh = mesh != _shownMesh;
            float weight = Current * 100f;
            if (fresh || Mathf.Abs(weight - _shownWeight) >= 0.05f)
            {
                _renderer.SetBlendShapeWeight(index, weight);
                _shownWeight = weight;
            }
            if (_variationsOf.TryGetValue(mesh, out var variations))
                for (int i = 0; i < variations.Length && i < CurrentVariety.Length; i++)
                {
                    float w = CurrentVariety[i] * 100f;
                    if (!fresh && Mathf.Abs(w - _shownVariety[i]) < 0.05f) continue;
                    _renderer.SetBlendShapeWeight(variations[i], w);
                    _shownVariety[i] = w;
                }
            _shownMesh = mesh;
        }

        private static float Ease(float current, float target, float k)
        {
            float next = current + (target - current) * k;
            return Mathf.Abs(target - next) < 0.002f ? target : next;
        }

        /// <summary>Bone names from the skin's bone paths ("Root_Joint/.../Base HumanBackpack" -> "Base HumanBackpack").</summary>
        internal static string[] BoneNamesOf(Diz.Skinning.Skin skin) => BoneNames(skin);

        private static string[] BoneNames(Diz.Skinning.Skin skin)
        {
            var paths = skin != null ? skin._bonePaths : null;
            if (paths == null) return null;
            var names = new string[paths.Length];
            for (int i = 0; i < paths.Length; i++)
            {
                var p = paths[i] ?? "";
                int slash = p.LastIndexOf('/');
                names[i] = slash >= 0 ? p.Substring(slash + 1) : p;
            }
            return names;
        }

        public override string ToString() =>
            $"{Wearer} {Pack?.ShortName.Localized() ?? "?"} ({(_backpack != null ? _original.Body : _plainOriginal)?.name ?? "no mesh"})";
    }
}
