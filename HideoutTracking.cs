using BepInEx.Configuration;
using EFT;
using EFT.Hideout;
using EFT.InventoryLogic;
using HarmonyLib;

namespace LightweightQuestCheckmarks;

public sealed partial class Plugin
{
    private ConfigEntry<bool> _showHideout;
    private HideoutRepresentation _trackedHideout;
    private ProfileIndex _hideoutIndex;
    private string _hideoutProfileId;

    private void TrackHideout(HideoutRepresentation hideout, Profile profile)
    {
        if (profile == null)
        {
            return;
        }

        var index = _profiles.GetValue(profile, value => new ProfileIndex(value));
        if (!ReferenceEquals(hideout, _trackedHideout) || !ReferenceEquals(index, _hideoutIndex))
        {
            StopTrackingHideout();
            _trackedHideout = hideout;
            _hideoutIndex = index;
            _hideoutProfileId = profile.Id;
        }

        if (_showHideout.Value)
        {
            QueueHideoutUpdate();
        }
    }

    private void StopTrackingHideout()
    {
        if (_hideoutIndex is { Failed: false } && _showHideout.Value)
        {
            _hideoutIndex.UseHideout(null);
            _pending.Add(_hideoutIndex);
        }

        _trackedHideout = null;
        _hideoutIndex = null;
        _hideoutProfileId = null;
    }

    private void QueueHideoutUpdate()
    {
        if (_hideoutIndex is { Failed: false })
        {
            _hideoutIndex.UseHideout(_showHideout.Value ? _trackedHideout : null);
            _pending.Add(_hideoutIndex);
        }
    }

    private void AreaChanged(AreaData area)
    {
        if (_showHideout.Value && _trackedHideout != null && _trackedHideout.AreaDatas?.Contains(area) == true)
        {
            QueueHideoutUpdate();
        }
    }

    [HarmonyPatch(typeof(HideoutRepresentation), nameof(HideoutRepresentation.SetInventoryController))]
    private static class HideoutInventoryAssigned
    {
        private static void Postfix(HideoutRepresentation __instance, InventoryController __0)
        {
            _plugin.TrackHideout(__instance, __0?.Profile as Profile);
        }
    }

    [HarmonyPatch(typeof(HideoutRepresentation), nameof(HideoutRepresentation.DeInit))]
    private static class HideoutClosing
    {
        private static void Prefix(HideoutRepresentation __instance)
        {
            if (ReferenceEquals(__instance, _plugin._trackedHideout))
            {
                _plugin.StopTrackingHideout();
            }
        }
    }

    [HarmonyPatch(typeof(AreaData), nameof(AreaData.CurrentLevel), MethodType.Setter)]
    private static class HideoutLevelChanged
    {
        private static void Prefix(AreaData __instance, int __0)
        {
            if (__instance.CurrentLevel != __0)
            {
                _plugin.AreaChanged(__instance);
            }
        }
    }

    [HarmonyPatch(typeof(AreaData), nameof(AreaData.Status), MethodType.Setter)]
    private static class HideoutStatusChanged
    {
        private static void Prefix(AreaData __instance, EAreaStatus __0)
        {
            if (HideoutRequirements.UpgradeInProgress(__instance.Status) != HideoutRequirements.UpgradeInProgress(__0))
            {
                _plugin.AreaChanged(__instance);
            }
        }
    }

    [HarmonyPatch(typeof(ItemRequirement), nameof(ItemRequirement.IntCount), MethodType.Setter)]
    private static class HideoutQuantityChanged
    {
        private static void Prefix(ItemRequirement __instance, int __0)
        {
            if (_plugin._showHideout.Value && __instance.IntCount != __0 &&
                _plugin._hideoutIndex?.TracksHideoutRequirement(__instance) == true)
            {
                _plugin.QueueHideoutUpdate();
            }
        }
    }
}
