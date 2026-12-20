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
        public const string PluginVersion = "0.2.0";

        internal static ManualLogSource Log;
        internal static PackTracker Tracker;
        private static Settings _settings;

        private readonly HotReloadTeardown _teardown = new HotReloadTeardown();
        private GUIStyle _style;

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
            try { Tracker?.Tick(); }
            catch (Exception e) { Logger.LogError(e); }
        }

        private void OnDestroy() => _teardown.Run(Logger);

        internal static void Verbose(string message)
        {
            if (_settings != null && _settings.Verbose.Value) Log?.LogInfo(message);
        }

        // ---- debug readout -----------------------------------------------------------------

        private void OnGUI()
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
