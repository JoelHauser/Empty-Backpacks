using System;
using System.Text;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using DynamicBackpacks.Game;
using EFT;
using SPTushonka.Reflection.Il2Cpp;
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
    public sealed class Plugin : BasePlugin
    {
        public const string PluginGuid = "com.mybutthasarash.dynamicbackpacks";
        public const string PluginName = "Dynamic Backpacks";
        public const string PluginVersion = "2.0.0";

        /// <summary>The plugin's log (hides BasePlugin.Log, which is per instance).</summary>
        internal static new ManualLogSource Log;
        internal static Plugin Instance;
        internal static PackTracker Tracker;
        private static Settings _settings;

        private readonly HotReloadTeardown _teardown = new HotReloadTeardown();
        private GUIStyle _style;
        private PluginGui _gui;
        private PackCamera _packCamera;
        private bool _guiOn;

        public override void Load()
        {
            Log = base.Log;
            Instance = this;
            // BasePlugin is not a MonoBehaviour: Unity callbacks run on injected components. OnGUI has
            // its own, switched on only while something is drawn (each callback is a native crossing).
            Il2CppInjection.RegisterAll(typeof(Plugin).Assembly, Log);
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

            EnablePatches();
            var gunUndo = Compat.GunOnPackCompat.TryEnable();
            if (gunUndo != null) _teardown.Add(gunUndo);

            _gui = AddComponent<PluginGui>();
            _gui.enabled = false;
            AddComponent<PluginRunner>();

            Log.LogInfo($"{PluginName} {PluginVersion} loaded");
        }

        /// <summary>
        /// Every patch goes through ModulePatch (SPT 5.0 disables mods that patch with Harmony directly,
        /// analyzer rule SPT0014). One that fails is logged and costs only its own feature.
        /// </summary>
        private void EnablePatches()
        {
            Enable(new BackpackSkinInitPatch());
            Enable(new BackpackSkinUnskinPatch());
            Enable(new PlainSkinUnskinPatch());
            Enable(new LootInitPatch());
            Enable(new LootKillPatch());
            Enable(new GridPlaceItemPatch());
            Enable(new GridRemoveItemPatch());
            Enable(new GridRemoveAllPatch());
            Enable(new GridResizePatch());
            Enable(new GridClampSizePatch());
            Enable(new SlotViewCreatePatch());
            Enable(new SlotViewCreateItemPatch());
        }

        private void Enable(PackPatch patch)
        {
            try
            {
                patch.Enable();
                _teardown.Add(patch.Disable);
            }
            catch (Exception e) { Log.LogError($"{patch.GetType().Name} could not be applied: {e.GetBaseException().Message}"); }
        }

        internal void OnLateUpdate()
        {
            try { DemoKey(); }
            catch (Exception e) { Log.LogError($"Fill demo: {e}"); }
            try { Tracker?.Tick(); }
            catch (Exception e) { Log.LogError(e); }
            try { _packCamera?.Update(_settings.PackCameraOn.Value, _settings.PackCameraView.Value, _settings.PackCameraShows.Value,
                    _settings.PackCameraQuality.Value, _settings.PackCameraLight.Value, YourPack()); }
            catch (Exception e)
            {
                Log.LogError($"Pack camera: {e}");
                _settings.PackCameraOn.Value = false;
            }
            bool draws = _settings.Overlay.Value || (_packCamera != null && _packCamera.Showing);
            if (_gui != null && draws != _guiOn) _gui.enabled = _guiOn = draws;
        }

        internal void OnRunnerDestroyed() => _teardown.Run(Log);

        /// <summary>Read by the reload patch on every LoadItem: a plain static, no settings lookup on the hot path.</summary>
        internal static bool SkipPackReloads => _settings != null && _settings.Enabled.Value && _settings.NoReloadBlink.Value;

        /// <summary>Check before building a verbose message that reads game objects: every read is a native call.</summary>
        internal static bool IsVerbose => _settings != null && _settings.Verbose.Value;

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
                Log.LogInfo("Fill demo off");
                return;
            }
            var pack = YourPack()?.Pack;
            if (pack == null)
            {
                Log.LogInfo("Fill demo: you are not wearing a pack");
                return;
            }
            Tracker.Demo.Start(pack, Time.unscaledTime);
            Log.LogInfo($"Fill demo on: {pack.ShortName.Localized()}");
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

        internal void DrawGui()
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
            GUI.Label(new Rect(UMath.X(rect), UMath.YMax(rect) + 4f, size, 24f), line, _style);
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

    /// <summary>Runs the plugin's per-frame work. Nothing may escape into native code.</summary>
    public class PluginRunner : MonoBehaviour
    {
        public PluginRunner(IntPtr pointer) : base(pointer) { }

        private void LateUpdate()
        {
            try { Plugin.Instance?.OnLateUpdate(); }
            catch (Exception e) { Plugin.Log?.LogError(e); }
        }

        private void OnDestroy()
        {
            try { Plugin.Instance?.OnRunnerDestroyed(); }
            catch (Exception) { /* the game is going away */ }
        }
    }

    /// <summary>Draws the debug readout and the pack camera picture; enabled only while one of them is on.</summary>
    public class PluginGui : MonoBehaviour
    {
        public PluginGui(IntPtr pointer) : base(pointer) { }

        private void OnGUI()
        {
            try { Plugin.Instance?.DrawGui(); }
            catch (Exception e)
            {
                Plugin.Log?.LogError($"Debug readout: {e}");
                enabled = false;
            }
        }
    }
}
