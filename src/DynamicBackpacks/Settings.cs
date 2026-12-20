using System;
using BepInEx.Configuration;
using DynamicBackpacks.Core;

namespace DynamicBackpacks
{
    /// <summary>Which packs change shape.</summary>
    public enum PackScope
    {
        /// <summary>Only the Pilgrim, the pack the look was tuned on.</summary>
        PilgrimOnly,
        /// <summary>Every pack whose mesh has a Backpack bone (experimental until each is checked in game).</summary>
        AllPacks,
    }

    /// <summary>Debug: show this fullness instead of the real one.</summary>
    public enum ForcedFullness
    {
        Off,
        Empty,
        Quarter,
        Half,
        ThreeQuarters,
        Full,
    }

    /// <summary>The F12 settings.</summary>
    internal sealed class Settings
    {
        internal readonly ConfigEntry<bool> Enabled;
        internal readonly ConfigEntry<bool> YourPack;
        internal readonly ConfigEntry<bool> BotPacks;
        internal readonly ConfigEntry<bool> PreviewPacks;
        internal readonly ConfigEntry<bool> DroppedPacks;
        internal readonly ConfigEntry<PackScope> Scope;
        internal readonly ConfigEntry<bool> NoReloadBlink;

        internal readonly ConfigEntry<float> Strength;
        internal readonly ConfigEntry<float> EmptyDepth;
        internal readonly ConfigEntry<float> Sag;
        internal readonly ConfigEntry<float> Folds;
        internal readonly ConfigEntry<float> MinimumFullness;
        internal readonly ConfigEntry<float> Variety;
        internal readonly ConfigEntry<float> Transition;

        internal readonly ConfigEntry<float> UpdateDelay;

        internal readonly ConfigEntry<bool> Overlay;
        internal readonly ConfigEntry<ForcedFullness> Force;
        internal readonly ConfigEntry<bool> Verbose;
        internal readonly ConfigEntry<KeyboardShortcut> DemoKey;
        internal readonly ConfigEntry<float> DemoCycle;
        internal readonly ConfigEntry<bool> PackCameraOn;
        internal readonly ConfigEntry<Game.PackCameraQuality> PackCameraQuality;
        internal readonly ConfigEntry<bool> PackCameraLight;
        internal readonly ConfigEntry<Game.PackView> PackCameraView;
        internal readonly ConfigEntry<int> PackCameraSize;
        internal readonly ConfigEntry<Game.PackCameraShows> PackCameraShows;

        /// <summary>Raised when a setting that changes the meshes themselves changes.</summary>
        internal event Action ShapeChanged;

        internal Settings(ConfigFile config)
        {
            int order = 100;
            ConfigDescription D(string text, AcceptableValueBase range = null, bool advanced = false) =>
                new ConfigDescription(text, range, new ConfigurationManagerAttributes { Order = order--, IsAdvanced = advanced });

            const string general = "1. General";
            Enabled = config.Bind(general, "Enabled", true, D("Backpacks change shape with how full they are. Off puts every pack back to vanilla at once."));
            YourPack = config.Bind(general, "Your backpack", true, D("Your own pack, in raid and in third person."));
            BotPacks = config.Bind(general, "Bot backpacks", true, D("Packs on bots, other players and bodies."));
            PreviewPacks = config.Bind(general, "Inventory preview", true, D("The character model on the inventory and gear screens."));
            DroppedPacks = config.Bind(general, "Dropped and world packs", true, D("Packs lying on the ground, dropped or spawned as loot, look as full as they are."));
            NoReloadBlink = config.Bind(general, "No pack blink", true, D("The game rebuilds a worn pack's model every time an item goes in or out, which makes the pack blink (vanilla). On: the model is kept and just changes shape. Turn off only if another mod needs the rebuild."));
            Scope = config.Bind(general, "Packs", PackScope.AllPacks,
                D("AllPacks: every pack, vanilla and modded. PilgrimOnly: only the Pilgrim, the pack the look was first tuned on."));

            const string look = "2. Look";
            Strength = config.Bind(look, "Strength", 1f, D("How strongly an empty pack collapses. 0 is vanilla.", new AcceptableValueRange<float>(0f, 1f)));
            EmptyDepth = config.Bind(look, "Empty depth", 0.45f, D("How deep an empty pack still is, as a share of its full depth (at the top; the base keeps more).", new AcceptableValueRange<float>(0.25f, 0.9f)));
            Sag = config.Bind(look, "Sag", 0.07f, D("How far the top of an empty pack slumps down, as a share of its height.", new AcceptableValueRange<float>(0f, 0.15f)));
            Folds = config.Bind(look, "Folds (cm)", 1f, D("Depth of the creases in an empty pack's fabric.", new AcceptableValueRange<float>(0f, 2f)));
            Variety = config.Bind(look, "Variety", 1f, D("How differently bags fill depending on what is in them and where it sits: one side slack, settled low, lumpy with big items. 0 makes every bag of a kind fill the same.", new AcceptableValueRange<float>(0f, 1f)));
            MinimumFullness = config.Bind(look, "Minimum fullness", 0f, D("Packs never look emptier than this.", new AcceptableValueRange<float>(0f, 0.9f)));
            Transition = config.Bind(look, "Transition (s)", 0.6f, D("How long a pack takes to change shape after you add or take something.", new AcceptableValueRange<float>(0f, 3f)));

            const string performance = "3. Performance";
            UpdateDelay = config.Bind(performance, "Update delay (s)", 0.15f,
                D("Inventory changes are gathered for this long before a pack is measured again, so a burst of moves is one update.", new AcceptableValueRange<float>(0f, 1f)));

            const string debug = "4. Debug";
            Overlay = config.Bind(debug, "Show fullness", false, D("On-screen readout: fullness, cells used, profile and mesh state of your pack.", advanced: true));
            Force = config.Bind(debug, "Force fullness", ForcedFullness.Off, D("Show every pack at this fullness instead of its real one.", advanced: true));
            DemoKey = config.Bind(debug, "Fill demo key", new KeyboardShortcut(UnityEngine.KeyCode.Home), D("Press to make your pack fill up and empty again in a loop, with a new, different load each time. Press again to stop. Only what is drawn changes, never your real items.", advanced: true));
            DemoCycle = config.Bind(debug, "Fill demo cycle (s)", 8f, D("Seconds for one empty-full-empty cycle of the fill demo.", new AcceptableValueRange<float>(2f, 30f), advanced: true));
            PackCameraOn = config.Bind(debug, "Pack camera", false, D("A small view of your own pack in the corner of the screen, so you can watch it change as you fill it from the inventory in first person.", advanced: true));
            PackCameraView = config.Bind(debug, "Pack camera view", Game.PackView.BehindLeft, D("Where the pack camera looks from.", advanced: true));
            PackCameraQuality = config.Bind(debug, "Pack camera quality", Game.PackCameraQuality.High, D("Normal: 512 px. High: 1024 px, smoothed. Ultra: 2048 px, smoothed (heavier).", advanced: true));
            PackCameraLight = config.Bind(debug, "Pack camera light", true, D("A soft light that only the pack camera sees, so the pack is visible in dark places.", advanced: true));
            PackCameraShows = config.Bind(debug, "Pack camera shows", Game.PackCameraShows.PackAndBody, D("PackAndBody: your pack on your character. PackOnly: just the pack.", advanced: true));
            PackCameraSize = config.Bind(debug, "Pack camera size", 380, D("Size of the pack camera view on screen, in pixels.", new AcceptableValueRange<int>(160, 900), advanced: true));
            Verbose = config.Bind(debug, "Verbose logging", false, D("Log every pack attached, measured and built.", advanced: true));

            Strength.SettingChanged += (_, __) => ShapeChanged?.Invoke();
            EmptyDepth.SettingChanged += (_, __) => ShapeChanged?.Invoke();
            Sag.SettingChanged += (_, __) => ShapeChanged?.Invoke();
            Folds.SettingChanged += (_, __) => ShapeChanged?.Invoke();
        }

        /// <summary>The profile the current settings describe.</summary>
        internal DeformProfile Profile()
        {
            var p = new DeformProfile
            {
                Intensity = Strength.Value,
                MinDepth = EmptyDepth.Value,
                Sag = Sag.Value,
                FoldDepth = Folds.Value / 100f,
            };
            return p;
        }

        /// <summary>The forced fullness, or null when off.</summary>
        internal float? Forced()
        {
            switch (Force.Value)
            {
                case ForcedFullness.Empty: return 0f;
                case ForcedFullness.Quarter: return 0.25f;
                case ForcedFullness.Half: return 0.5f;
                case ForcedFullness.ThreeQuarters: return 0.75f;
                case ForcedFullness.Full: return 1f;
                default: return null;
            }
        }
    }

    /// <summary>Read by the F12 configuration manager (it looks the type up by name).</summary>
    internal sealed class ConfigurationManagerAttributes
    {
        public int? Order;
        public bool? IsAdvanced;
    }
}
