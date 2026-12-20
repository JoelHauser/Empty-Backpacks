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
        internal readonly Fixed<bool> YourPack = new Fixed<bool>(true);
        internal readonly Fixed<bool> BotPacks = new Fixed<bool>(true);
        internal readonly ConfigEntry<bool> PreviewPacks;
        internal readonly Fixed<bool> DroppedPacks = new Fixed<bool>(true);
        internal readonly Fixed<PackScope> Scope = new Fixed<PackScope>(PackScope.AllPacks);
        internal readonly Fixed<bool> NoReloadBlink = new Fixed<bool>(true);

        internal readonly Fixed<float> Strength = new Fixed<float>(1f);
        internal readonly Fixed<float> EmptyDepth = new Fixed<float>(0.45f);
        internal readonly Fixed<float> Sag = new Fixed<float>(0.07f);
        internal readonly Fixed<float> Folds = new Fixed<float>(1f);
        internal readonly Fixed<float> MinimumFullness = new Fixed<float>(0f);
        internal readonly Fixed<float> Variety = new Fixed<float>(1f);
        internal readonly Fixed<float> Transition = new Fixed<float>(0.6f);

        internal readonly Fixed<float> UpdateDelay = new Fixed<float>(0.15f);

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

        internal Settings(ConfigFile config)
        {
            int order = 100;
            ConfigDescription D(string text, AcceptableValueBase range = null, bool advanced = false) =>
                new ConfigDescription(text, range, new ConfigurationManagerAttributes { Order = order--, IsAdvanced = advanced });

            const string general = "1. General";
            Enabled = config.Bind(general, "Enabled", true, D("Backpacks change shape with how full they are. Off puts every pack back to vanilla at once."));
            PreviewPacks = config.Bind(general, "Inventory preview", true, D("The character model on the inventory and gear screens."));



            const string debug = "2. Debug";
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

    /// <summary>
    /// A value that used to be an F12 setting and is now fixed (Joel trimmed the menu 2026-12-20).
    /// Same <c>.Value</c> shape as a ConfigEntry, so the code reading it did not change.
    /// </summary>
    internal sealed class Fixed<T>
    {
        internal Fixed(T value) => Value = value;
        internal T Value { get; }
    }

    /// <summary>Read by the F12 configuration manager (it looks the type up by name).</summary>
    internal sealed class ConfigurationManagerAttributes
    {
        public int? Order;
        public bool? IsAdvanced;
    }
}
