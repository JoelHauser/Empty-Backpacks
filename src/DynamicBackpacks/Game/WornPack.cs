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
    /// One LOD of one pack on one body (players, bots, bodies and the inventory preview all dress
    /// packs through <see cref="BackpackSkin"/>).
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
        internal readonly BackpackSkin Skin;
        internal readonly PlayerBody Body;
        internal readonly Wearer Wearer;
        internal CompoundItem Pack;

        private readonly SkinnedMeshRenderer _renderer;
        private readonly BackpackSkinData _original;
        private readonly string[] _boneNames;
        private readonly Dictionary<Mesh, Mesh> _cloneOf = new Dictionary<Mesh, Mesh>();
        private readonly Dictionary<Mesh, int> _shapeOf = new Dictionary<Mesh, int>();
        private bool _applied;
        private Mesh _shownMesh;
        private float _shownWeight = -1f;

        /// <summary>Emptiness on show now (0 full, 1 empty), moving toward <see cref="Target"/>.</summary>
        internal float Current;
        internal float Target;
        internal bool Snap = true;
        internal string State { get; private set; } = "waiting";

        /// <summary>Sets the state; logged (verbose) only when it changes.</summary>
        internal void SetState(string state)
        {
            if (state == State) return;
            State = state;
            Plugin.Verbose($"{this}: {state}");
        }

        internal WornPack(BackpackSkin skin, PlayerBody body, Wearer wearer)
        {
            Skin = skin;
            Body = body;
            Wearer = wearer;
            _renderer = skin.SkinnedMeshRenderer;
            _original = skin.Data;
            _boneNames = BoneNames(skin.Skin);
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
                var state = meshes.Get(source, _boneNames, out var clone, out int index, out var info);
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
            foreach (var m in new[] { _original.Body, _original.Armor, _original.Vest, _original.ArmorVest })
                if (m != null && seen.Add(m)) yield return m;
        }

        private Mesh CloneOf(Mesh source) => source != null && _cloneOf.TryGetValue(source, out var c) ? c : source;

        private void Apply()
        {
            Skin.Data = new BackpackSkinData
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
            if (Skin != null) Skin.Data = _original;
            if (_renderer != null)
            {
                var shown = _renderer.sharedMesh;
                foreach (var pair in _cloneOf)
                    if (pair.Value == shown) _renderer.sharedMesh = pair.Key;
            }
            foreach (var clone in _cloneOf.Values) meshes.Release(clone);
            _cloneOf.Clear();
            _shapeOf.Clear();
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

            if (Snap || transition <= 0f) Current = Target;
            else
            {
                // Exponential ease: quick at first, settles gently; about 95% there after 'transition'.
                float k = 1f - Mathf.Exp(-3f * deltaTime / transition);
                Current += (Target - Current) * k;
                if (Mathf.Abs(Target - Current) < 0.002f) Current = Target;
            }
            Snap = false;

            float weight = Current * 100f;
            // A new mesh (armour or rig changed) starts at weight 0, so set it again.
            if (mesh == _shownMesh && Mathf.Abs(weight - _shownWeight) < 0.05f) return;
            _renderer.SetBlendShapeWeight(index, weight);
            _shownMesh = mesh;
            _shownWeight = weight;
        }

        /// <summary>Bone names from the skin's bone paths ("Root_Joint/.../Base HumanBackpack" -> "Base HumanBackpack").</summary>
        private static string[] BoneNames(Skin skin)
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

        public override string ToString() => $"{Wearer} {Pack?.ShortName.Localized() ?? "?"} ({_original.Body?.name ?? "no mesh"})";
    }
}
