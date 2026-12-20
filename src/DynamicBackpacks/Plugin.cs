using System;
using System.Text;
using BepInEx;
using BepInEx.Logging;
using DynamicBackpacks.Game;
using HarmonyLib;
using EFT;
using UnityEngine;

namespace DynamicBackpacks
{
    /// <summary>
    /// Dynamic Backpacks: worn packs look as full as they are. Purely visual; no item, grid,
    /// weight or profile data is ever changed, so the mod can be removed at any time.
    /// </summary>
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    // Soft: only so BackpackGunSlot loads first when it is installed (see Compat/GunOnPackCompat).
    [BepInDependency(Compat.GunOnPackCompat.Guid, BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.mybutthasarash.dynamicbackpacks";
        public const string PluginName = "Dynamic Backpacks";
        public const string PluginVersion = "1.0.0";

        internal static ManualLogSource Log;
        internal static PackTracker Tracker;
        private static Settings _settings;

        private readonly HotReloadTeardown _teardown = new HotReloadTeardown();
        private GUIStyle _style;
        private PackCamera _packCamera;

        private void Awake()
        {
            Log = Logger;
            _settings = new Settings(Config);
            Tracker = new PackTracker(_settings);
            _teardown.Add(() =>
            {
                Tracker?.Dispose();
                Tracker = null;
            });

            _packCamera = new PackCamera();
            _teardown.Add(() => _packCamera?.Dispose());

            EventHandler onEnabled = (_, __) => { if (!_settings.Enabled.Value) Tracker?.RestoreAll(); };
            _settings.Enabled.SettingChanged += onEnabled;
            _teardown.Add(() => _settings.Enabled.SettingChanged -= onEnabled);

            var harmony = new Harmony(PluginGuid);
            harmony.PatchAll(typeof(Plugin).Assembly);
            _teardown.Add(harmony.UnpatchSelf);
            var gunUndo = Compat.GunOnPackCompat.TryEnable(harmony);
            if (gunUndo != null) _teardown.Add(gunUndo);

            Logger.LogInfo($"{PluginName} {PluginVersion} loaded");
        }

        private void LateUpdate()
        {
            try { DemoKey(); }
            catch (Exception e) { Logger.LogError($"Fill demo: {e}"); }
            try { Tracker?.Tick(); }
            catch (Exception e) { Logger.LogError(e); }
            try { _packCamera?.Update(_settings.PackCameraOn.Value, _settings.PackCameraView.Value, _settings.PackCameraShows.Value,
                    _settings.PackCameraQuality.Value, _settings.PackCameraLight.Value, YourPack()); }
            catch (Exception e)
            {
                Logger.LogError($"Pack camera: {e}");
                _settings.PackCameraOn.Value = false;
            }
        }

        private void OnDestroy() => _teardown.Run(Logger);

        /// <summary>Read by the reload patch on every LoadItem: a plain static, no settings lookup on the hot path.</summary>
        internal static bool SkipPackReloads => _settings != null && _settings.Enabled.Value && _settings.NoReloadBlink.Value;

        internal static void Verbose(string message)
        {
            if (_settings != null && _settings.Verbose.Value) Log?.LogInfo(message);
        }

        /// <summary>The fill demo key: starts the demo on your pack, or stops it.</summary>
        private void DemoKey()
        {
            if (Tracker == null || !_settings.DemoKey.Value.IsDown()) return;
            if (Tracker.Demo.Active)
            {
                Tracker.Demo.Stop();
                Logger.LogInfo("Fill demo off");
                return;
            }
            var pack = YourPack()?.Pack;
            if (pack == null)
            {
                Logger.LogInfo("Fill demo: you are not wearing a pack");
                return;
            }
            Tracker.Demo.Start(pack, Time.unscaledTime);
            Logger.LogInfo($"Fill demo on: {pack.ShortName.Localized()}");
        }

        /// <summary>Your own worn pack, its highest-detail LOD (most vertices).</summary>
        private static WornPack YourPack()
        {
            if (Tracker == null) return null;
            WornPack best = null;
            foreach (var w in Tracker.Worn)
            {
                if (w.Wearer != Wearer.You || w.Skin == null) continue;
                var m = w.Skin.SkinnedMeshRenderer != null ? w.Skin.SkinnedMeshRenderer.sharedMesh : null;
                if (m == null) continue;
                if (best == null || m.vertexCount > best.Skin.SkinnedMeshRenderer.sharedMesh.vertexCount) best = w;
            }
            return best;
        }

        // ---- debug readout -----------------------------------------------------------------

        private void OnGUI()
        {
            DrawPackCamera();
            DrawReadout();
        }

        private void DrawPackCamera()
        {
            if (_settings == null || _packCamera == null || !_packCamera.Showing || _packCamera.Texture == null) return;
            if (_style == null) _style = new GUIStyle(GUI.skin.label) { fontSize = 14, richText = true };
            float size = _settings.PackCameraSize.Value;
            var rect = new Rect(Screen.width - size - 24f, Screen.height - size - 60f, size, size);
            GUI.DrawTexture(rect, _packCamera.Texture, ScaleMode.ScaleToFit, false);
            var pack = YourPack();
            var state = pack != null ? Tracker.StateOf(pack.Pack) : null;
            string line = Tracker.Demo.Active ? $"<b>Fill demo</b>  {Tracker.Demo.Fullness:P0} full (press {_settings.DemoKey.Value} to stop)"
                : state != null ? $"<b>Your pack</b>  {state.Fullness:P0} full ({state.Occupied}/{state.Total} cells)" : "<b>Your pack</b>";
            GUI.Label(new Rect(rect.x, rect.yMax + 4f, size, 24f), line, _style);
        }

        private void DrawReadout()
        {
            if (_settings == null || !_settings.Overlay.Value || Tracker == null) return;
            if (_style == null) _style = new GUIStyle(GUI.skin.label) { fontSize = 14, richText = true };
            var text = new StringBuilder();
            text.Append("<b>Dynamic Backpacks</b>  ").Append(Tracker.MeshCount).Append(" meshes\n");
            int shown = 0;
            foreach (var worn in Tracker.Worn)
            {
                if (worn.Wearer == Wearer.Bot) continue;
                var state = Tracker.StateOf(worn.Pack);
                text.Append(worn.Wearer).Append(": ").Append(worn.Pack?.ShortName.Localized() ?? "?");
                if (state != null) text.Append($"  {state.Occupied}/{state.Total} cells  {state.Fullness:P0} full");
                text.Append($"  emptiness {worn.Current:0.00}->{worn.Target:0.00}  [{worn.State}]\n");
                if (++shown >= 6) break;
            }
            int bots = 0;
            foreach (var worn in Tracker.Worn) if (worn.Wearer == Wearer.Bot) bots++;
            text.Append(bots).Append(" bot pack models tracked");
            GUI.Label(new Rect(20, 200, 1100, 400), text.ToString(), _style);
        }
    }
}
