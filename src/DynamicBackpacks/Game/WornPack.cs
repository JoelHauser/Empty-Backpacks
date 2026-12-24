using System;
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
    /// changes; <see cref="Restore"/> puts the originals back. On IL2CPP reading <c>Data</c> gives a
    /// boxed copy, so it is changed by writing a whole new value back, never through the copy.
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

        /// <summary>This skin's native address: its key in the tracker.</summary>
        internal readonly IntPtr Key;
        /// <summary>Spreads the settled bots' checks over different frames.</summary>
        internal readonly int Slot;
        private static int _slots;
        internal float SinceUpdate;

        private readonly SkinnedMeshRenderer _renderer;
        // The four vanilla meshes (Body, Armor, Vest, ArmorVest), and each different one once.
        // Pinned: while our copies are in place nothing the game can see refers to them.
        private readonly Mesh[] _original = new Mesh[4];
        private readonly Mesh[] _variants;
        private bool _released;
        private int _version = -1;
        private readonly string[] _boneNames;
        // Keyed by the mesh's native address (hashing a mesh is a native call on IL2CPP).
        private readonly Dictionary<IntPtr, Mesh> _cloneOf = new Dictionary<IntPtr, Mesh>();
        private readonly Dictionary<IntPtr, int> _shapeOf = new Dictionary<IntPtr, int>();
        private readonly Dictionary<IntPtr, int[]> _variationsOf = new Dictionary<IntPtr, int[]>();
        private readonly float[] _shownVariety = new float[Core.Variety.Count];
        private bool _applied;
        private bool _dataSwapped;
        /// <summary>Left vanilla (failed, or another mod's mesh): tried again only on a recheck or a new build.</summary>
        private bool _blocked;
        private IntPtr _shownMesh;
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
            Settled = false;
            if (Plugin.IsVerbose) Plugin.Verbose($"{this}: {state}");
        }

        internal WornPack(AbstractSkin skin, PlayerBody body, Wearer wearer)
        {
            Skin = skin;
            Body = body;
            Wearer = wearer;
            _renderer = skin.SkinnedMeshRenderer;
            Key = skin.Pointer;
            Slot = _slots++ & 0xffff;
            _backpack = skin.TryCast<BackpackSkin>();
            if (_backpack != null)
            {
                var data = _backpack.Data;
                _original[0] = data.Body;
                _original[1] = data.Armor;
                _original[2] = data.Vest;
                _original[3] = data.ArmorVest;
                _boneNames = BoneNames(_backpack.Skin);
            }
            else
            {
                _plainOriginal = _renderer != null ? _renderer.sharedMesh : null;
                _boneNames = BoneNames(skin.TryCast<Diz.Skinning.Skin>());
            }

            var variants = new List<Mesh>(4);
            foreach (var m in _backpack != null ? _original : new[] { _plainOriginal })
                if (m != null && !variants.Exists(x => x.Pointer == m.Pointer)) variants.Add(m);
            _variants = variants.ToArray();
            foreach (var m in _variants) MeshPins.Add(m);
        }

        internal bool Alive => Skin != null && _renderer != null && Body != null;

        internal bool Applied => _applied;

        /// <summary>Showing what it should, nothing left to ease or build.</summary>
        internal bool Settled { get; private set; }

        /// <summary>No longer followed: lets the game unload the vanilla meshes again. After <see cref="Restore"/>.</summary>
        internal void Release()
        {
            if (_released) return;
            _released = true;
            foreach (var m in _variants) MeshPins.Remove(m);
        }

        /// <summary>The pack item this model shows, read from the body's backpack slot.</summary>
        internal CompoundItem ResolvePack()
        {
            if (Body == null || !Body.SlotViews.TryGetByKey(EquipmentSlot.Backpack, out var view) || view == null) return null;
            return view.ContainedItem?.Value?.TryCast<CompoundItem>();
        }

        /// <summary>
        /// Builds (or picks up) the copies of all four meshes and swaps them in once every one is
        /// ready, so switching armour or rig later never shows a vanilla mesh.
        /// </summary>
        /// <param name="recheck">Look even though no mesh was built since the last look.</param>
        internal void Prepare(DeformedMeshes meshes, bool recheck)
        {
            if ((_applied || _blocked) && !recheck && _version == meshes.Version) return;
            _version = meshes.Version;
            _blocked = false;
            bool ready = true;
            string failed = null;
            bool changed = false;
            foreach (var source in _variants)
            {
                var state = meshes.Get(source, Pack, _boneNames, out var clone, out int index, out var variations, out var info);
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
                if (!_cloneOf.TryGetValue(source.Pointer, out var had) || had.Pointer != clone.Pointer)
                {
                    changed = true;
                    if (had is not null) meshes.Release(had);
                    meshes.Acquire(clone);
                    _cloneOf[source.Pointer] = clone;
                    _shapeOf[clone.Pointer] = index;
                    _variationsOf[clone.Pointer] = variations ?? new int[0];
                }
            }
            if (failed != null)
            {
                SetState("vanilla: " + failed);
                if (_applied) Restore(meshes);
                _blocked = true;
                return;
            }
            if (!ready)
            {
                if (!_applied) SetState("building");
                return;
            }
            if (changed || !_applied) Apply();
        }

        private Mesh CloneOf(Mesh source) => source != null && _cloneOf.TryGetValue(source.Pointer, out var c) ? c : source;

        private static BackpackSkinData Boxed(Mesh body, Mesh armor, Mesh vest, Mesh armorVest) =>
            new BackpackSkinData { Body = body, Armor = armor, Vest = vest, ArmorVest = armorVest };

        private void Apply()
        {
            if (_backpack != null)
            {
                _backpack.Data = Boxed(CloneOf(_original[0]), CloneOf(_original[1]), CloneOf(_original[2]), CloneOf(_original[3]));
                _dataSwapped = true;
            }
            // The binding already chose a vanilla mesh; show its copy now.
            var shown = _renderer.sharedMesh;
            if (shown != null && _cloneOf.TryGetValue(shown.Pointer, out var copy)) _renderer.sharedMesh = copy;
            else if (shown != null && !_shapeOf.ContainsKey(shown.Pointer))
            {
                // Something else put its own mesh here: leave it alone.
                SetState("vanilla: renderer shows a mesh that is not one of this pack's");
                _blocked = true;
                return;
            }
            _applied = true;
            _shownMesh = IntPtr.Zero;
            SetState("deformable");
        }

        /// <summary>Puts the vanilla meshes back. Safe to call more than once.</summary>
        internal void Restore(DeformedMeshes meshes)
        {
            Settled = false;
            if (_dataSwapped && _backpack != null) _backpack.Data = Boxed(_original[0], _original[1], _original[2], _original[3]);
            if (_renderer != null)
            {
                var shown = _renderer.sharedMesh;
                if (shown is not null)
                    foreach (var source in _variants)
                        if (_cloneOf.TryGetValue(source.Pointer, out var copy) && copy.Pointer == shown.Pointer)
                        {
                            _renderer.sharedMesh = source;
                            break;
                        }
            }
            foreach (var clone in _cloneOf.Values) meshes.Release(clone);
            _cloneOf.Clear();
            _shapeOf.Clear();
            _variationsOf.Clear();
            _applied = false;
            _dataSwapped = false;
            _shownMesh = IntPtr.Zero;
            _shownWeight = -1f;
        }

        /// <summary>Every frame while applied: eases toward the target and sets the weight if it changed.</summary>
        internal void Show(float deltaTime, float transition)
        {
            if (!_applied || _renderer == null) return;
            var mesh = _renderer.sharedMesh;
            if (mesh is null || !_shapeOf.TryGetValue(mesh.Pointer, out int index)) return;

            // Exponential ease: quick at first, settles gently; about 95% there after 'transition'.
            float k = Snap || transition <= 0f ? 1f : 1f - (float)Math.Exp(-3f * deltaTime / transition);
            Current = Ease(Current, Target, k);
            for (int i = 0; i < CurrentVariety.Length; i++)
                CurrentVariety[i] = Ease(CurrentVariety[i], i < TargetVariety.Length ? TargetVariety[i] : 0f, k);
            Snap = false;
            bool settled = Current == Target;
            for (int i = 0; settled && i < CurrentVariety.Length; i++)
                settled = CurrentVariety[i] == (i < TargetVariety.Length ? TargetVariety[i] : 0f);
            Settled = settled;

            // A new mesh (armour or rig changed) starts at weight 0, so set everything again.
            bool fresh = mesh.Pointer != _shownMesh;
            float weight = Current * 100f;
            if (fresh || Math.Abs(weight - _shownWeight) >= 0.05f)
            {
                _renderer.SetBlendShapeWeight(index, weight);
                _shownWeight = weight;
            }
            if (_variationsOf.TryGetValue(mesh.Pointer, out var variations))
                for (int i = 0; i < variations.Length && i < CurrentVariety.Length; i++)
                {
                    float w = CurrentVariety[i] * 100f;
                    if (!fresh && Math.Abs(w - _shownVariety[i]) < 0.05f) continue;
                    _renderer.SetBlendShapeWeight(variations[i], w);
                    _shownVariety[i] = w;
                }
            _shownMesh = mesh.Pointer;
        }

        private static float Ease(float current, float target, float k)
        {
            float next = current + (target - current) * k;
            return Math.Abs(target - next) < 0.002f ? target : next;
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
            $"{Wearer} {Pack?.ShortName.Localized() ?? "?"} ({(_backpack != null ? _original[0] : _plainOriginal)?.name ?? "no mesh"})";
    }
}
