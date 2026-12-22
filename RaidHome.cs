using System;
using System.Collections.Generic;
using EFT;
using HarmonyLib;

namespace LightweightQuestCheckmarks;

internal sealed class RaidHome
{
    private readonly string _pmcId;
    private readonly string _scavId;
    private readonly Dictionary<MongoID, (int Total, int FoundInRaid)> _counts;

    public RaidHome(string pmcId, string scavId, Dictionary<MongoID, (int Total, int FoundInRaid)> counts,
        HideoutRequirements hideout)
    {
        _pmcId = pmcId;
        _scavId = scavId;
        _counts = counts;
        Hideout = hideout;
    }

    public HideoutRequirements Hideout { get; }

    public bool Matches(Profile profile)
    {
        return profile.Inventory?.Stash == null &&
            (profile.Id == _pmcId || (_scavId != null && profile.Id == _scavId));
    }

    public (int Total, int FoundInRaid) Get(MongoID templateId)
    {
        return _counts.TryGetValue(templateId, out var counts) ? counts : default;
    }
}

public sealed partial class Plugin
{
    private Profile _departingPmc;
    private HideoutRequirements _departingHideout;
    private RaidHome _raidHome;
    private bool _raidHideoutFailureLogged;
    private bool _raidStashFailureLogged;

    private void CaptureDepartingHideout(Profile pmc)
    {
        ClearRaidHome();
        _departingPmc = pmc;
        if (!_showHideout.Value || pmc == null || !_profiles.TryGetValue(pmc, out var index) || index.Failed)
        {
            return;
        }

        try
        {
            _departingHideout = index.CaptureHideout();
        }
        catch (Exception error)
        {
            if (!_raidHideoutFailureLogged)
            {
                _raidHideoutFailureLogged = true;
                Log.LogError($"Could not capture home hideout requirements for this raid.\n{error}");
            }
        }
    }

    private void CaptureRaidHome(Profile pmc, Profile scav)
    {
        var hideout = ReferenceEquals(pmc, _departingPmc) ? _departingHideout : null;
        ClearRaidHome();
        if (pmc?.Inventory?.Stash == null)
        {
            return;
        }

        var index = _profiles.GetValue(pmc, profile => new ProfileIndex(profile));
        if (index.Failed)
        {
            return;
        }

        try
        {
            var counts = index.CaptureStash();
            _raidHome = new RaidHome(pmc.Id, scav?.Id, counts, hideout);
        }
        catch (Exception error)
        {
            _pending.Add(index);
            if (!_raidStashFailureLogged)
            {
                _raidStashFailureLogged = true;
                Log.LogError($"Could not capture home stash counts for this raid.\n{error}");
            }
        }
    }

    private void ClearRaidHome()
    {
        _departingPmc = null;
        _departingHideout = null;
        _raidHome = null;
    }

    [HarmonyPatch(typeof(TarkovApplication), nameof(TarkovApplication.LocalGameMatching),
        new[] { typeof(TimeAndWeatherSettings), typeof(bool), typeof(Il2CppSystem.Threading.CancellationToken) })]
    private static class RaidMatching
    {
        private static void Prefix(TarkovApplication __instance)
        {
            _plugin.CaptureDepartingHideout(__instance.Session?.Profile);
        }
    }

    [HarmonyPatch(typeof(TarkovApplication), nameof(TarkovApplication.LocalGameCreate))]
    private static class RaidCreating
    {
        private static void Prefix(TarkovApplication __instance)
        {
            var session = __instance.Session;
            _plugin.CaptureRaidHome(session?.Profile, session?.ProfileOfPet);
        }
    }

    [HarmonyPatch(typeof(TarkovApplication), nameof(TarkovApplication.ComebackToMainMenu))]
    private static class RaidReturning
    {
        private static void Prefix()
        {
            _plugin.ClearRaidHome();
            _plugin._raidIndex?.Disconnect();
            _plugin._raidIndex = null;
        }
    }
}
