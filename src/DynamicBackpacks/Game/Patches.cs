using Diz.Skinning;
using EFT;
using EFT.InventoryLogic;
using EFT.Visual;
using HarmonyLib;

namespace DynamicBackpacks.Game
{
    // Four small patches, all observers: none changes what the game does.
    //
    // BackpackSkin.Init  - SkinDress.Init calls it once per LOD whenever a pack model is dressed
    //                      onto any body: your player, bots, bodies, the inventory preview.
    // BackpackSkin.Unskin - the model is put away (pool, death of the body, slot emptied).
    // Grid.SetLayout     - the only place a grid's occupancy map is written for an item, on every
    //                      add/remove whatever moved it (UI, bots, network, other mods). Also runs
    //                      for the game's own "lift, test, put back" checks; those just mark the
    //                      pack dirty and measure the same, which costs nothing visible.
    // Grid.ClampSize     - resizes stretching grids.

    [HarmonyPatch(typeof(BackpackSkin), nameof(BackpackSkin.Init), new[] { typeof(Skeleton), typeof(PlayerBody) })]
    internal static class BackpackSkinInitPatch
    {
        [HarmonyPostfix]
        private static void Postfix(BackpackSkin __instance, PlayerBody playerBody) =>
            Plugin.Tracker?.Attach(__instance, playerBody);
    }

    // Plain Skin.Unskin: the Sanitar medbag and the belt bag are dressed with plain skins (attached
    // in ReloadPatches' CreateAndParent postfix). Called for every plain skin; untracked ones are one lookup.
    [HarmonyPatch(typeof(Skin), nameof(Skin.Unskin))]
    internal static class PlainSkinUnskinPatch
    {
        [HarmonyPrefix]
        private static void Prefix(Skin __instance) => Plugin.Tracker?.Detach(__instance);
    }

    [HarmonyPatch(typeof(BackpackSkin), nameof(BackpackSkin.Unskin))]
    internal static class BackpackSkinUnskinPatch
    {
        [HarmonyPrefix]
        private static void Prefix(BackpackSkin __instance) => Plugin.Tracker?.Detach(__instance);
    }

    // LootItem.Init / Kill: a pack starts / stops lying in the world (dropped by anyone, or spawned as loot).
    [HarmonyPatch(typeof(EFT.Interactive.LootItem), nameof(EFT.Interactive.LootItem.Init))]
    internal static class LootInitPatch
    {
        [HarmonyPostfix]
        private static void Postfix(EFT.Interactive.LootItem __instance) => Plugin.Tracker?.TrackLoot(__instance);
    }

    [HarmonyPatch(typeof(EFT.Interactive.LootItem), nameof(EFT.Interactive.LootItem.Kill))]
    internal static class LootKillPatch
    {
        [HarmonyPrefix]
        private static void Prefix(EFT.Interactive.LootItem __instance) => Plugin.Tracker?.ForgetLoot(__instance);
    }

    [HarmonyPatch(typeof(Grid), nameof(Grid.SetLayout), new[] { typeof(IntVec2), typeof(LocationInGrid), typeof(bool), typeof(bool) })]
    internal static class GridSetLayoutPatch
    {
        [HarmonyPostfix]
        private static void Postfix(Grid __instance) => Plugin.Tracker?.GridChanged(__instance.ParentItem);
    }

    [HarmonyPatch(typeof(Grid), nameof(Grid.ClampSize))]
    internal static class GridClampSizePatch
    {
        [HarmonyPostfix]
        private static void Postfix(Grid __instance) => Plugin.Tracker?.GridChanged(__instance.ParentItem);
    }
}
