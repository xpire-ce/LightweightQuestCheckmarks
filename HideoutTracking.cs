using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using EFT;
using EFT.Hideout;
using EFT.InventoryLogic;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace LightweightQuestCheckmarks;

public sealed partial class Plugin
{
    private readonly List<Il2CppSystem.Action> _hideoutUnsubscribers = new();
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

        StopTrackingHideout();
        _trackedHideout = hideout;
        _hideoutIndex = _profiles.GetValue(profile, value => new ProfileIndex(value));
        _hideoutProfileId = profile.Id;

        foreach (var area in hideout.AreaDatas)
        {
            if (area?.Template == null || !area.Template.Enabled)
            {
                continue;
            }

            var upgrading = HideoutRequirements.UpgradeInProgress(area.Status);
            Il2CppSystem.Action<bool> levelChanged = (System.Action<bool>)(_ => Refresh());
            Il2CppSystem.Action statusChanged = (System.Action)(() =>
            {
                var current = HideoutRequirements.UpgradeInProgress(area.Status);
                if (current != upgrading)
                {
                    upgrading = current;
                    Refresh();
                }
            });

            _hideoutUnsubscribers.Add(area.LevelUpdated.Subscribe(levelChanged));
            _hideoutUnsubscribers.Add(area.StatusUpdated.Subscribe(statusChanged));
        }

        Refresh();

        void Refresh()
        {
            if (_showHideout.Value && _trackedHideout?.Pointer == hideout.Pointer)
            {
                QueueHideoutUpdate();
            }
        }
    }

    private void StopTrackingHideout()
    {
        foreach (var unsubscribe in _hideoutUnsubscribers)
        {
            unsubscribe?.Invoke();
        }

        _hideoutUnsubscribers.Clear();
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

    private sealed class HideoutControllersReady : ModulePatch
    {
        public HideoutControllersReady() : base(Id)
        {
        }

        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.DeclaredMethod(typeof(HideoutRepresentation),
                nameof(HideoutRepresentation.SetupControllers));
        }

        [PatchPostfix]
        private static void Postfix(HideoutRepresentation __instance, InventoryController __0)
        {
            _plugin.TrackHideout(__instance, __0?.Profile?.TryCast<Profile>());
        }
    }

    [HarmonyPatch(typeof(HideoutRepresentation), nameof(HideoutRepresentation.DeInit))]
    private static class HideoutClosing
    {
        private static void Prefix(HideoutRepresentation __instance)
        {
            if (_plugin._trackedHideout?.Pointer == __instance.Pointer)
            {
                _plugin.StopTrackingHideout();
            }
        }
    }
}
