using System.Linq;
using System.Reflection;
using Diz.Skinning;
using EFT.Interactive;
using EFT.InventoryLogic;
using EFT.Visual;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace DynamicBackpacks.Game
{
    // Small patches, all observers: none changes what the game does.
    //
    // BackpackSkin.Init   - SkinDress.Init calls it once per LOD whenever a pack model is dressed
    //                       onto any body: your player, bots, bodies, the inventory preview.
    // BackpackSkin.Unskin - the model is put away (pool, death of the body, slot emptied).
    // Grid.*              - every way a grid's occupancy changes, whatever moved the item (UI, bots,
    //                       network, other mods). 4.1 patched the one method that writes the map,
    //                       Grid.SetLayout; EFT 1.3.5's compiler inlined it into RemoveItem, Resize
    //                       and others, where a patch never runs, so its callers are patched instead.

    internal sealed class BackpackSkinInitPatch : PackPatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(BackpackSkin), nameof(BackpackSkin.Init));

        [PatchPostfix]
        private static void Postfix(BackpackSkin __instance, EFT.PlayerBody playerBody) => Plugin.Tracker?.Attach(__instance, playerBody);
    }

    internal sealed class BackpackSkinUnskinPatch : PackPatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(BackpackSkin), nameof(BackpackSkin.Unskin));

        [PatchPrefix]
        private static void Prefix(BackpackSkin __instance) => Plugin.Tracker?.Detach(__instance);
    }

    // Plain Skin.Unskin: the Sanitar medbag and the belt bag are dressed with plain skins (attached
    // in ReloadPatches' CreateAndParent postfix). Called for every plain skin; untracked ones are one lookup.
    internal sealed class PlainSkinUnskinPatch : PackPatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(Skin), nameof(Skin.Unskin));

        [PatchPrefix]
        private static void Prefix(Skin __instance) => Plugin.Tracker?.Detach(__instance);
    }

    // LootItem.Init / Kill: a pack starts / stops lying in the world (dropped by anyone, or spawned as loot).
    // 1.3.5 has a second, empty Init() whose native body is shared with ten thousand other methods:
    // only the one that takes the item may ever be patched.
    internal sealed class LootInitPatch : PackPatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.GetDeclaredMethods(typeof(LootItem))
                .Single(m => m.Name == nameof(LootItem.Init) && m.GetParameters().Any(p => p.ParameterType == typeof(Item)));

        [PatchPostfix]
        private static void Postfix(LootItem __instance) => Plugin.Tracker?.TrackLoot(__instance);
    }

    internal sealed class LootKillPatch : PackPatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(LootItem), nameof(LootItem.Kill));

        [PatchPrefix]
        private static void Prefix(LootItem __instance) => Plugin.Tracker?.ForgetLoot(__instance);
    }

    internal sealed class GridPlaceItemPatch : PackPatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(Grid), nameof(Grid.PlaceItem));

        [PatchPostfix]
        private static void Postfix(Grid __instance) => Plugin.Tracker?.GridChanged(__instance);
    }

    internal sealed class GridRemoveItemPatch : PackPatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(Grid), nameof(Grid.RemoveItem));

        [PatchPostfix]
        private static void Postfix(Grid __instance) => Plugin.Tracker?.GridChanged(__instance);
    }

    internal sealed class GridRemoveAllPatch : PackPatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(Grid), nameof(Grid.RemoveAll));

        [PatchPostfix]
        private static void Postfix(Grid __instance) => Plugin.Tracker?.GridChanged(__instance);
    }

    // An item folded, unfolded or grew where it lies.
    internal sealed class GridResizePatch : PackPatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(Grid), nameof(Grid.Resize));

        [PatchPostfix]
        private static void Postfix(Grid __instance) => Plugin.Tracker?.GridChanged(__instance);
    }

    internal sealed class GridClampSizePatch : PackPatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(Grid), nameof(Grid.ClampSize));

        [PatchPostfix]
        private static void Postfix(Grid __instance) => Plugin.Tracker?.GridChanged(__instance);
    }
}
