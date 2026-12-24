using System;
using System.Collections.Generic;
using System.Reflection;
using Diz.Skinning;
using EFT;
using EFT.InventoryLogic;
using EFT.Visual;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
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
        /// <summary>
        /// Which item a backpack slot's current model was built for. The objects are kept (not just
        /// their addresses) so an address can't be reused while it is in the table; <see cref="Prune"/>
        /// lets go of slots whose model went away.
        /// </summary>
        private sealed class Entry
        {
            internal PlayerBody.SlotView View;
            internal Item Item;
            internal GameObject Model;
        }

        private static readonly Dictionary<IntPtr, Entry> Shown = new Dictionary<IntPtr, Entry>();
        private static readonly List<IntPtr> Gone = new List<IntPtr>();

        internal static int Skipped;

        internal static void Remember(PlayerBody.SlotView view)
        {
            var item = view._item;
            var model = view._model;
            if (item == null || model == null) Shown.Remove(view.Pointer);
            else Shown[view.Pointer] = new Entry { View = view, Item = item, Model = model };
        }

        /// <summary>True when the slot shows, right now, a model built for this very item.</summary>
        internal static bool Shows(PlayerBody.SlotView view, Item item)
        {
            if (item == null || !Shown.TryGetValue(view.Pointer, out var entry) || entry.Item.Pointer != item.Pointer) return false;
            var model = view._model;
            return model != null && model.Pointer == entry.Model.Pointer && model.activeInHierarchy;
        }

        internal static void Prune()
        {
            if (Shown.Count == 0) return;
            Gone.Clear();
            foreach (var pair in Shown)
            {
                var model = pair.Value.Model != null ? pair.Value.View._model : null;
                if (model == null || model.Pointer != pair.Value.Model.Pointer) Gone.Add(pair.Key);
            }
            foreach (var key in Gone) Shown.Remove(key);
        }

        internal static void Clear() => Shown.Clear();
    }

    internal sealed class SlotViewCreatePatch : PackPatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(PlayerBody.SlotView), nameof(PlayerBody.SlotView.CreateAndParent));

        [PatchPostfix]
        private static void Postfix(PlayerBody.SlotView __instance)
        {
            try
            {
                if (__instance.EquipmentSlot != EquipmentSlot.Backpack) return;
                ReloadGuard.Remember(__instance);

                // Packs dressed with plain skins (Sanitar medbag, belt bag) never call BackpackSkin.Init:
                // attach their LODs here, right after the game dressed them and before they are drawn.
                var dresses = __instance.Dresses;
                if (dresses == null || Plugin.Tracker == null) return;
                foreach (var dress in dresses)
                {
                    var lods = dress != null ? dress.TryCast<SkinDress>()?._lods : null;
                    if (lods == null) continue;
                    foreach (var lod in lods)
                    {
                        var plain = lod != null ? lod.TryCast<Skin>() : null;
                        if (plain != null) Plugin.Tracker.Attach(plain, __instance._playerBody);
                    }
                }
            }
            catch (Exception e) { Plugin.Log.LogError($"Pack model dressed: {e}"); }
        }
    }

    // Patched on CreateItemAsync, not LoadItem, as on 4.1. On 1.3.5 neither is inlined.
    internal sealed class SlotViewCreateItemPatch : PackPatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(PlayerBody.SlotView), nameof(PlayerBody.SlotView.CreateItemAsync));

        [PatchPrefix]
        private static bool Prefix(PlayerBody.SlotView __instance, Item item, ref Il2CppSystem.Threading.Tasks.Task __result)
        {
            try
            {
                if (!Plugin.SkipPackReloads || __instance.EquipmentSlot != EquipmentSlot.Backpack) return true;
                if (!ReloadGuard.Shows(__instance, item)) return true;
                var done = Il2CppSystem.Threading.Tasks.Task.CompletedTask;
                if (done == null) return true;
                __result = done;
                ReloadGuard.Skipped++;
                return false;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Pack reload: {e}");
                return true;
            }
        }
    }
}
