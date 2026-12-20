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
            /// <summary>Where each item sits, for the variety weights.</summary>
            internal readonly List<Core.Footprint> Items = new List<Core.Footprint>();
            private float[] _variety;
            private float _varietyShown = -1f, _varietyStrength = -1f;
            internal bool ContentsChanged = true;

            /// <summary>Variety weights, recomputed only when the contents or the inputs change (no per-frame garbage).</summary>
            internal float[] VarietyFor(float shown, string packId, float strength)
            {
                if (_variety == null || ContentsChanged || Math.Abs(shown - _varietyShown) > 0.0005f || strength != _varietyStrength)
                {
                    _variety = Core.Variety.Weights(shown, Items, packId, strength);
                    _varietyShown = shown;
                    _varietyStrength = strength;
                    ContentsChanged = false;
                }
                return _variety;
            }
            internal float DirtySince = -1f;
            internal int Users;
            /// <summary>Emptiness last on show, so a re-dressed model carries on instead of snapping.</summary>
            internal float Shown = -1f;
            /// <summary>Variety weights last on show, carried to the next model like <see cref="Shown"/>.</summary>
            internal readonly float[] ShownVariety = new float[Core.Variety.Count];
            /// <summary>When the last model of this pack went away (kept a while: the game re-dresses on every move).</summary>
            internal float UnusedSince = -1f;
        }

        /// <summary>The Pilgrim, the pack the first version is tuned on.</summary>
        internal const string PilgrimTemplate = "59e763f286f7742ee57895da";

        private readonly Settings _settings;
        private readonly DeformedMeshes _meshes;
        private readonly DroppedPacks _dropped;
        internal readonly FillDemo Demo = new FillDemo();
        private readonly Dictionary<Diz.Skinning.AbstractSkin, WornPack> _worn = new Dictionary<Diz.Skinning.AbstractSkin, WornPack>();
        private readonly Dictionary<CompoundItem, PackState> _packs = new Dictionary<CompoundItem, PackState>();
        private readonly List<WornPack> _scratch = new List<WornPack>();
        private float _nextResolve;
        private float _rebuildAt = -1f;
        private float _nextHeartbeat;
        private int _ticks;

        internal PackTracker(Settings settings)
        {
            _settings = settings;
            _meshes = new DeformedMeshes(settings.Profile());
            _dropped = new DroppedPacks(settings.Profile(), BindItem, UnbindItem);
            _settings.ShapeChanged += OnShapeChanged;
        }

        internal IEnumerable<WornPack> Worn => _worn.Values;
        internal int MeshCount => _meshes.Count;
        internal DeformedMeshes Meshes => _meshes;
        internal IReadOnlyList<DroppedPacks.Dropped> Dropped => _dropped.All;

        internal void TrackLoot(EFT.Interactive.LootItem loot)
        {
            try { _dropped.Track(loot); }
            catch (Exception e) { Plugin.Log.LogError($"Tracking a dropped pack: {e}"); }
        }

        internal void ForgetLoot(EFT.Interactive.LootItem loot) => _dropped.Forget(loot);

        /// <summary>Extra lines for the verbose heartbeat (compatibility modules add theirs).</summary>
        internal event Action<Action<string>> Reporting;

        internal PackState StateOf(CompoundItem pack) => pack != null && _packs.TryGetValue(pack, out var s) ? s : null;

        // ---- events from the patches -------------------------------------------------------

        internal void Attach(Diz.Skinning.AbstractSkin skin, PlayerBody body)
        {
            if (skin == null || body == null || skin.SkinnedMeshRenderer == null) return;
            Detach(skin);
            // Never take one of our own copies for the vanilla mesh: restoring would then keep it.
            if ((skin is BackpackSkin b && _meshes.IsOurs(b.Data.Body)) || _meshes.IsOurs(skin.SkinnedMeshRenderer.sharedMesh))
            {
                Plugin.Log.LogWarning($"{skin.name}: already shows a Dynamic Backpacks mesh, left alone");
                return;
            }
            var worn = new WornPack(skin, body, WearerOf(body));
            _worn[skin] = worn;
            Bind(worn, worn.ResolvePack());
            var state = StateOf(worn.Pack);
            if (state != null && state.Shown >= 0f)
            {
                worn.Current = state.Shown;
                Array.Copy(state.ShownVariety, worn.CurrentVariety, worn.CurrentVariety.Length);
                worn.Snap = false;
            }
            // The game reloads the pack model on every contents change (SlotView: item.ChildrenChanged ->
            // LoadItem) and swaps old for new in one step. Shape the new model right here, before it is
            // ever drawn, carrying on from the old one's shape: waiting for LateUpdate let it show one
            // frame as the full vanilla mesh, which looked like the pack blinking.
            try { UpdateWorn(worn, 0f, resolve: false); }
            catch (Exception e) { Plugin.Log.LogError($"{worn}: {e}"); }
            Plugin.Verbose($"Attached {worn}");
        }

        internal void Detach(Diz.Skinning.AbstractSkin skin)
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
            _ticks++;
            _meshes.Tick();
            Demo.Tick(now, _settings.DemoCycle.Value, _settings.MinimumFullness.Value, _settings.Variety.Value);

            if (_rebuildAt >= 0f && now >= _rebuildAt)
            {
                _rebuildAt = -1f;
                _meshes.SetProfile(_settings.Profile());
                _dropped.SetProfile(_settings.Profile());
            }

            // Models get reused for another pack item (bot pools): re-read the slot now and then.
            bool resolve = now >= _nextResolve;
            if (resolve)
            {
                _nextResolve = now + 1f;
                Prune(now);
            }

            foreach (var pair in _packs)
            {
                var state = pair.Value;
                if (state.DirtySince >= 0f && now - state.DirtySince >= _settings.UpdateDelay.Value) Measure(pair.Key, state);
            }


            _dropped.Tick(DroppedState, _settings.Enabled.Value && _settings.DroppedPacks.Value);

            if (_settings.Verbose.Value) Heartbeat(now);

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
                    UpdateWorn(worn, dt, resolve);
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

        /// <summary>One pack model: what it should show, and easing toward it by <paramref name="dt"/>.</summary>
        private void UpdateWorn(WornPack worn, float dt, bool resolve)
        {
            if (resolve)
            {
                var pack = worn.ResolvePack();
                if (pack != worn.Pack) Bind(worn, pack);
            }
            string off = WhyOff(worn);
            if (off != null)
            {
                if (worn.Applied) worn.Restore(_meshes);
                worn.SetState("off: " + off);
                return;
            }
            worn.Prepare(_meshes);
            var state = StateOf(worn.Pack);
            float minimum = _settings.MinimumFullness.Value;
            if (Demo.Active && ReferenceEquals(worn.Pack, Demo.Pack))
            {
                // Debug fill demo: drawn only, continuous, so no easing on top of it.
                worn.Target = 1f - (minimum + (1f - minimum) * Demo.Fullness);
                worn.TargetVariety = Demo.Variety;
                worn.Show(dt, 0f);
                return;
            }
            float fullness = _settings.Forced() ?? (state != null ? state.Fullness : 1f);
            float shown = minimum + (1f - minimum) * Mathf.Clamp01(fullness);
            worn.Target = 1f - shown;
            if (state != null) worn.TargetVariety = state.VarietyFor(shown, worn.Pack.Id, _settings.Variety.Value);
            worn.Show(dt, _settings.Transition.Value);
            if (state != null && worn.Applied)
            {
                state.Shown = worn.Current;
                Array.Copy(worn.CurrentVariety, state.ShownVariety, state.ShownVariety.Length);
            }
        }

        /// <summary>Verbose only: proof the update runs, and what every pack is doing.</summary>
        private void Heartbeat(float now)
        {
            if (now < _nextHeartbeat) return;
            _nextHeartbeat = now + 5f;
            Plugin.Verbose($"Update running ({_ticks} frames in 5 s): {_worn.Count} pack models, {_packs.Count} packs, {_meshes.Count} meshes");
            _ticks = 0;
            foreach (var worn in _worn.Values)
                Plugin.Verbose($"  {worn}: {worn.State}, emptiness {worn.Current:0.00} -> {worn.Target:0.00}");
            foreach (var d in _dropped.All)
                Plugin.Verbose($"  Dropped {d.Pack?.StringTemplateId} ({d.Originals[0]?.name}): {d.State}");
            Reporting?.Invoke(Plugin.Verbose);
            Plugin.Verbose($"  Pack model rebuilds skipped (no blink): {ReloadGuard.Skipped}");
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
            _dropped.Dispose();
            _worn.Clear();
            _packs.Clear();
            _meshes.Dispose();
        }

        // ---- helpers -----------------------------------------------------------------------

        /// <summary>What a dropped pack should show: the same fullness and variety it would have worn.</summary>
        private (float, float[], bool) DroppedState(CompoundItem pack)
        {
            var state = StateOf(pack);
            if (state == null) return (0f, null, false);
            float? forced = _settings.Forced();
            float minimum = _settings.MinimumFullness.Value;
            float fullness = forced ?? state.Fullness;
            float shown = minimum + (1f - minimum) * Mathf.Clamp01(fullness);
            if (_settings.Scope.Value != PackScope.AllPacks && pack.StringTemplateId != PilgrimTemplate) return (0f, null, true);
            return (1f - shown, state.VarietyFor(shown, pack.Id, _settings.Variety.Value), true);
        }

        private void BindItem(CompoundItem pack)
        {
            if (!_packs.TryGetValue(pack, out var state))
            {
                _packs[pack] = state = new PackState();
                Measure(pack, state);
            }
            else if (state.Users <= 0) Measure(pack, state);
            state.Users++;
            state.UnusedSince = -1f;
        }

        private void UnbindItem(CompoundItem pack)
        {
            if (pack != null && _packs.TryGetValue(pack, out var old) && --old.Users <= 0) old.UnusedSince = Time.unscaledTime;
        }

        private void OnShapeChanged() => _rebuildAt = Time.unscaledTime + 0.5f;

        /// <summary>Null when the pack should change shape, else why not.</summary>
        private string WhyOff(WornPack worn)
        {
            if (!_settings.Enabled.Value) return "mod disabled";
            if (worn.Pack == null) return "no pack item in the slot";
            switch (worn.Wearer)
            {
                case Wearer.You: if (!_settings.YourPack.Value) return "Your backpack is off"; break;
                case Wearer.Bot: if (!_settings.BotPacks.Value) return "Bot backpacks is off"; break;
                case Wearer.Preview: if (!_settings.PreviewPacks.Value) return "Inventory preview is off"; break;
            }
            if (_settings.Scope.Value != PackScope.AllPacks && worn.Pack.StringTemplateId != PilgrimTemplate) return "not a Pilgrim (Packs = PilgrimOnly)";
            return null;
        }

        private void Prune(float now)
        {
            List<CompoundItem> gone = null;
            foreach (var pair in _packs)
                if (pair.Value.Users <= 0 && pair.Value.UnusedSince >= 0f && now - pair.Value.UnusedSince > 30f)
                    (gone ?? (gone = new List<CompoundItem>())).Add(pair.Key);
            if (gone != null)
                foreach (var pack in gone) _packs.Remove(pack);
        }

        private void Bind(WornPack worn, CompoundItem pack)
        {
            if (worn.Pack != null && _packs.TryGetValue(worn.Pack, out var old) && --old.Users <= 0) old.UnusedSince = Time.unscaledTime;
            worn.Pack = pack;
            worn.Snap = true;
            if (pack == null) return;
            if (!_packs.TryGetValue(pack, out var state))
            {
                _packs[pack] = state = new PackState();
                Measure(pack, state);
            }
            else if (state.Users <= 0) Measure(pack, state);
            state.Users++;
            state.UnusedSince = -1f;
        }

        private void Measure(CompoundItem pack, PackState state)
        {
            state.DirtySince = -1f;
            state.ContentsChanged = true;
            if (!Fullness.Measure(pack, state.Items, out state.Occupied, out state.Total))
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
