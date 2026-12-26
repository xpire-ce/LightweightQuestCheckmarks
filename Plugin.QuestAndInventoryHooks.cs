using EFT;
using EFT.InventoryLogic;
using EFT.Quests;
using HarmonyLib;

namespace LightweightQuestCheckmarks;

public sealed partial class Plugin
{
    private ProfileIndex _menuIndex;
    private ProfileIndex _raidIndex;

    private ProfileIndex FindController(QuestController controller)
    {
        if (_menuIndex?.Controller == controller)
        {
            return _menuIndex;
        }

        return _raidIndex?.Controller == controller ? _raidIndex : null;
    }

    private void QueueProfileUpdate(ProfileIndex index)
    {
        if (!index.Failed)
        {
            _pending.Add(index);
        }
    }

    private void InventoryChanged(ItemController controller, Item item)
    {
        var index = _menuIndex?.InventoryController == controller ? _menuIndex : _raidIndex;
        if (item != null && index is { Failed: false } && index.InventoryController == controller)
        {
            index.Counts.Touch(item);
            _pending.Add(index);
        }
    }

    [HarmonyPatch(typeof(QuestController), MethodType.Constructor,
        new[] { typeof(Profile), typeof(InventoryController) })]
    private static class QuestControllerCreated
    {
        private static void Prefix(QuestController __instance, Profile __0, InventoryController __1)
        {
            var index = _plugin._profiles.GetValue(__0, profile => new ProfileIndex(profile));
            if (__0.Inventory?.Stash == null)
            {
                _plugin._raidIndex?.Disconnect();
                if (ReferenceEquals(_plugin._menuIndex, index))
                {
                    _plugin._menuIndex.Disconnect();
                    _plugin._menuIndex = null;
                }

                _plugin._raidIndex = index;
            }
            else
            {
                _plugin._menuIndex?.Disconnect();
                _plugin._menuIndex = index;
            }

            index.Connect(__instance, __1, _plugin.QueueProfileUpdate);
        }

        private static void Postfix(QuestController __instance)
        {
            _plugin.FindController(__instance)?.WatchConditions();
        }
    }

    [HarmonyPatch(typeof(QuestController), "CreateConditionalList")]
    private static class QuestBookCreated
    {
        private static void Postfix(QuestController __instance, ConditionalBook<Quest> __result)
        {
            if (_plugin.FindController(__instance) is { Failed: false } index)
            {
                index.WatchConditions();
                index.UseBook((__result as QuestBook) ?? __instance.Quests);
                _plugin._questBookReady = true;
                _plugin.RequestUsesIfEnabled();
                _plugin._pending.Add(index);
                if (!index.CatalogueRequested)
                {
                    index.CatalogueRequested = true;
                    _ = _plugin.FetchCatalogue(index);
                }
            }
        }
    }

    [HarmonyPatch(typeof(QuestController), nameof(QuestController.ManageConditional))]
    private static class QuestManaged
    {
        private static void Postfix(QuestController __instance, Quest __0)
        {
            if (_plugin.FindController(__instance) is { Failed: false } index)
            {
                index.TrackQuest(__0);
            }
        }
    }

    [HarmonyPatch(typeof(ItemController), nameof(ItemController.RaiseAddEvent),
        new[] { typeof(AddItemEventArgs) })]
    private static class ItemAdded
    {
        private static void Postfix(ItemController __instance, AddItemEventArgs __0)
        {
            if (__0.Status != CommandStatus.Begin)
            {
                _plugin.InventoryChanged(__instance, __0.Item);
            }
        }
    }

    [HarmonyPatch(typeof(ItemController), nameof(ItemController.RaiseRemoveEvent),
        new[] { typeof(RemoveItemEventArgs) })]
    private static class ItemRemoved
    {
        private static void Postfix(ItemController __instance, RemoveItemEventArgs __0)
        {
            if (__0.Status != CommandStatus.Begin)
            {
                _plugin.InventoryChanged(__instance, __0.Item);
            }
        }
    }

    [HarmonyPatch(typeof(ItemController), nameof(ItemController.RaiseEvent),
        new[] { typeof(RefreshItemEventArgs) })]
    private static class ItemRefreshed
    {
        private static void Postfix(ItemController __instance, RefreshItemEventArgs __0)
        {
            _plugin.InventoryChanged(__instance, __0.Item);
        }
    }

    [HarmonyPatch(typeof(InventoryController), nameof(InventoryController.ReplaceInventory))]
    private static class InventoryReplaced
    {
        private static void Postfix(InventoryController __instance)
        {
            var index = _plugin._menuIndex?.InventoryController == __instance ? _plugin._menuIndex : _plugin._raidIndex;
            if (index is { Failed: false } && index.InventoryController == __instance)
            {
                _plugin.QueueProfileUpdate(index);
            }
        }
    }
}
