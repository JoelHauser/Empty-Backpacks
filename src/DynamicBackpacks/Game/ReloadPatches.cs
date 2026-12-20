using System.Runtime.CompilerServices;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;
using UnityEngine;

namespace DynamicBackpacks.Game
{
    /// <summary>
    /// Stops the vanilla pack blink. On every change to a pack's contents the game throws the pack
    /// model away and builds it again (PlayerBody.SlotView subscribes LoadItem to the item's
    /// ChildrenChanged), and the swap shows: the pack blinks on every item moved in or out, for you
    /// and for everyone who sees you. A pack's model does not depend on what is inside it, so when
    /// the backpack slot already shows a model of this very item, the reload is skipped; Dynamic
    /// Backpacks then eases the existing model to its new shape. A different pack (or none) still
    /// loads as vanilla.
    /// </summary>
    internal static class ReloadGuard
    {
        /// <summary>Which item each backpack slot's current model was built for.</summary>
        internal static readonly ConditionalWeakTable<PlayerBody.SlotView, Item> Shown = new ConditionalWeakTable<PlayerBody.SlotView, Item>();

        internal static int Skipped;
    }

    [HarmonyPatch(typeof(PlayerBody.SlotView), nameof(PlayerBody.SlotView.CreateAndParent))]
    internal static class SlotViewCreatePatch
    {
        [HarmonyPostfix]
        private static void Postfix(PlayerBody.SlotView __instance)
        {
            if (__instance.EquipmentSlot != EquipmentSlot.Backpack) return;
            ReloadGuard.Shown.Remove(__instance);
            if (__instance._item != null) ReloadGuard.Shown.Add(__instance, __instance._item);

            // Packs dressed with plain skins (Sanitar medbag, belt bag) never call BackpackSkin.Init:
            // attach their LODs here, right after the game dressed them and before they are drawn.
            var dresses = __instance.Dresses;
            if (dresses == null || Plugin.Tracker == null) return;
            foreach (var dress in dresses)
                if (dress is EFT.Visual.SkinDress skinDress && skinDress._lods != null)
                    foreach (var lod in skinDress._lods)
                        if (lod is Diz.Skinning.Skin plain) Plugin.Tracker.Attach(plain, __instance._playerBody);
        }
    }

    // Patched on CreateItemAsync, not LoadItem: LoadItem is one line, and Mono may inline it into
    // its callers, where a patch would never run. CreateItemAsync is the async method it calls.
    [HarmonyPatch(typeof(PlayerBody.SlotView), nameof(PlayerBody.SlotView.CreateItemAsync))]
    internal static class SlotViewCreateItemPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(PlayerBody.SlotView __instance, Item item, ref System.Threading.Tasks.Task __result)
        {
            if (!Plugin.SkipPackReloads || __instance.EquipmentSlot != EquipmentSlot.Backpack) return true;
            if (item == null || __instance._model == null || !__instance._model.activeInHierarchy) return true;
            if (!ReloadGuard.Shown.TryGetValue(__instance, out var shown) || !ReferenceEquals(shown, item)) return true;
            ReloadGuard.Skipped++;
            __result = System.Threading.Tasks.Task.CompletedTask;
            return false;
        }
    }
}
