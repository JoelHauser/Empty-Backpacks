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

    [HarmonyPatch(typeof(BackpackSkin), nameof(BackpackSkin.Unskin))]
    internal static class BackpackSkinUnskinPatch
    {
        [HarmonyPrefix]
        private static void Prefix(BackpackSkin __instance) => Plugin.Tracker?.Detach(__instance);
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
