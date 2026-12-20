using System;
using System.Collections.Generic;
using EFT;
using EFT.InventoryLogic;
using EFT.Visual;
using UnityEngine;

namespace DynamicBackpacks.Game
{
    /// <summary>
    /// Every worn pack model in the scene, and how full each pack item is.
    /// <para>
    /// Updates are event driven: the grid patches mark a pack dirty when its occupancy changes, and
    /// it is measured again only after <see cref="Settings.UpdateDelay"/> with no further change,
    /// so a burst of moves (a looting bot, a multi-move) is one measurement. Nothing scans
    /// inventories per frame. The per-frame work is the ease of packs still changing shape.
    /// </para>
    /// </summary>
    internal sealed class PackTracker : IDisposable
    {
        /// <summary>Fullness of one pack item, shared by all its models (LODs, preview).</summary>
        internal sealed class PackState
        {
            internal int Occupied, Total;
            internal float Fullness;
            internal float DirtySince = -1f;
            internal int Users;
        }

        /// <summary>The Pilgrim, the pack the first version is tuned on.</summary>
        internal const string PilgrimTemplate = "59e763f286f7742ee57895da";

        private readonly Settings _settings;
        private readonly DeformedMeshes _meshes;
        private readonly Dictionary<BackpackSkin, WornPack> _worn = new Dictionary<BackpackSkin, WornPack>();
        private readonly Dictionary<CompoundItem, PackState> _packs = new Dictionary<CompoundItem, PackState>();
        private readonly List<WornPack> _scratch = new List<WornPack>();
        private float _nextResolve;
        private float _rebuildAt = -1f;

        internal PackTracker(Settings settings)
        {
            _settings = settings;
            _meshes = new DeformedMeshes(settings.Profile());
            _settings.ShapeChanged += OnShapeChanged;
        }

        internal IEnumerable<WornPack> Worn => _worn.Values;
        internal int MeshCount => _meshes.Count;

        internal PackState StateOf(CompoundItem pack) => pack != null && _packs.TryGetValue(pack, out var s) ? s : null;

        // ---- events from the patches -------------------------------------------------------

        internal void Attach(BackpackSkin skin, PlayerBody body)
        {
            if (skin == null || body == null) return;
            Detach(skin);
            // Never take one of our own copies for the vanilla mesh: restoring would then keep it.
            if (_meshes.IsOurs(skin.Data.Body) || _meshes.IsOurs(skin.SkinnedMeshRenderer.sharedMesh))
            {
                Plugin.Log.LogWarning($"{skin.name}: already shows a Dynamic Backpacks mesh, left alone");
                return;
            }
            var worn = new WornPack(skin, body, WearerOf(body));
            _worn[skin] = worn;
            Bind(worn, worn.ResolvePack());
            Plugin.Verbose($"Attached {worn}");
        }

        internal void Detach(BackpackSkin skin)
        {
            if (skin == null || !_worn.TryGetValue(skin, out var worn)) return;
            _worn.Remove(skin);
            worn.Restore(_meshes);
            Bind(worn, null);
            Plugin.Verbose($"Detached {worn}");
        }

        /// <summary>A grid's occupancy changed (or may have). Cheap: one lookup.</summary>
        internal void GridChanged(CompoundItem parent)
        {
            if (parent != null && _packs.TryGetValue(parent, out var state) && state.DirtySince < 0f)
                state.DirtySince = Time.unscaledTime;
        }

        // ---- per frame ---------------------------------------------------------------------

        internal void Tick()
        {
            float now = Time.unscaledTime;
            float dt = Time.unscaledDeltaTime;
            _meshes.Tick();

            if (_rebuildAt >= 0f && now >= _rebuildAt)
            {
                _rebuildAt = -1f;
                _meshes.SetProfile(_settings.Profile());
            }

            // Models get reused for another pack item (bot pools): re-read the slot now and then.
            bool resolve = now >= _nextResolve;
            if (resolve) _nextResolve = now + 1f;

            foreach (var pair in _packs)
            {
                var state = pair.Value;
                if (state.DirtySince >= 0f && now - state.DirtySince >= _settings.UpdateDelay.Value) Measure(pair.Key, state);
            }

            float? forced = _settings.Forced();
            float minimum = _settings.MinimumFullness.Value;
            float transition = _settings.Transition.Value;

            _scratch.Clear();
            _scratch.AddRange(_worn.Values);
            foreach (var worn in _scratch)
            {
                try
                {
                    if (!worn.Alive)
                    {
                        _worn.Remove(worn.Skin);
                        worn.Restore(_meshes);
                        Bind(worn, null);
                        continue;
                    }
                    if (resolve)
                    {
                        var pack = worn.ResolvePack();
                        if (pack != worn.Pack) Bind(worn, pack);
                    }
                    if (!Wanted(worn))
                    {
                        if (worn.Applied) worn.Restore(_meshes);
                        worn.State = "off for this pack";
                        continue;
                    }
                    worn.Prepare(_meshes);
                    var state = StateOf(worn.Pack);
                    float fullness = forced ?? (state != null ? state.Fullness : 1f);
                    float shown = minimum + (1f - minimum) * Mathf.Clamp01(fullness);
                    worn.Target = 1f - shown;
                    worn.Show(dt, transition);
                }
                catch (Exception e)
                {
                    // One odd pack must not stop the rest: put it back to vanilla and drop it.
                    Plugin.Log.LogError($"{worn}: {e}");
                    _worn.Remove(worn.Skin);
                    try { worn.Restore(_meshes); } catch { }
                    Bind(worn, null);
                }
            }
        }

        /// <summary>Everything back to vanilla, e.g. when the mod is switched off in F12.</summary>
        internal void RestoreAll()
        {
            foreach (var worn in _worn.Values)
            {
                try { worn.Restore(_meshes); }
                catch (Exception e) { Plugin.Log.LogError($"Restoring {worn}: {e}"); }
                worn.Snap = true;
            }
        }

        public void Dispose()
        {
            _settings.ShapeChanged -= OnShapeChanged;
            RestoreAll();
            _worn.Clear();
            _packs.Clear();
            _meshes.Dispose();
        }

        // ---- helpers -----------------------------------------------------------------------

        private void OnShapeChanged() => _rebuildAt = Time.unscaledTime + 0.5f;

        private bool Wanted(WornPack worn)
        {
            if (!_settings.Enabled.Value || worn.Pack == null) return false;
            switch (worn.Wearer)
            {
                case Wearer.You: if (!_settings.YourPack.Value) return false; break;
                case Wearer.Bot: if (!_settings.BotPacks.Value) return false; break;
                case Wearer.Preview: if (!_settings.PreviewPacks.Value) return false; break;
            }
            return _settings.Scope.Value == PackScope.AllPacks || worn.Pack.StringTemplateId == PilgrimTemplate;
        }

        private void Bind(WornPack worn, CompoundItem pack)
        {
            if (worn.Pack != null && _packs.TryGetValue(worn.Pack, out var old) && --old.Users <= 0) _packs.Remove(worn.Pack);
            worn.Pack = pack;
            worn.Snap = true;
            if (pack == null) return;
            if (!_packs.TryGetValue(pack, out var state))
            {
                _packs[pack] = state = new PackState();
                Measure(pack, state);
            }
            state.Users++;
        }

        private void Measure(CompoundItem pack, PackState state)
        {
            state.DirtySince = -1f;
            if (!Fullness.Measure(pack, out state.Occupied, out state.Total))
            {
                state.Fullness = 1f;
                return;
            }
            float before = state.Fullness;
            state.Fullness = (float)state.Occupied / state.Total;
            if (Mathf.Abs(before - state.Fullness) > 0.001f)
                Plugin.Verbose($"{pack.StringTemplateId}: {state.Occupied}/{state.Total} cells, {state.Fullness:P0} full");
        }

        private static Wearer WearerOf(PlayerBody body)
        {
            var player = body.GetComponentInParent<Player>();
            if (player == null) return Wearer.Preview;
            return player.IsYourPlayer ? Wearer.You : Wearer.Bot;
        }
    }
}
