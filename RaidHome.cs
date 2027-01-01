using System;
using System.Collections.Generic;
using EFT;
using EFT.Quests;
using HarmonyLib;

namespace LightweightQuestCheckmarks;

internal sealed class RaidHome
{
    private readonly string _pmcId;
    private readonly string _scavId;
    private readonly Dictionary<MongoID, (int Total, int FoundInRaid)> _counts;

    public RaidHome(string pmcId, string scavId, Dictionary<MongoID, (int Total, int FoundInRaid)> counts,
        HideoutRequirements hideout, Dictionary<string, EQuestStatus> quests)
    {
        _pmcId = pmcId;
        _scavId = scavId;
        _counts = counts;
        Hideout = hideout;
        Quests = quests;
    }

    public HideoutRequirements Hideout { get; }
    public Dictionary<string, EQuestStatus> Quests { get; }

    public bool Matches(Profile profile)
    {
        return profile.Inventory?.Stash == null &&
            (profile.Id == _pmcId || (_scavId != null && profile.Id == _scavId));
    }

    public (int Total, int FoundInRaid)? Get(MongoID templateId)
    {
        if (_counts == null)
        {
            return null;
        }

        return _counts.TryGetValue(templateId, out var counts) ? counts : (0, 0);
    }
}

public sealed partial class Plugin
{
    private string _departingPmcId;
    private HideoutRequirements _departingHideout;
    private Dictionary<MongoID, (int Total, int FoundInRaid)> _departingStash;
    private RaidHome _raidHome;
    private bool _raidHideoutFailureLogged;
    private bool _raidStashFailureLogged;

    private void CaptureDepartingHome(Profile pmc)
    {
        if (pmc == null || _raidHome?.Matches(pmc) == true)
        {
            return;
        }

        ClearRaidHome();
        _departingPmcId = pmc.Id;
        _departingHideout = CaptureHomeHideout(pmc);
        _departingStash = CaptureHomeStash(pmc);
    }

    private HideoutRequirements CaptureHomeHideout(Profile pmc)
    {
        if (pmc == null || pmc.Id != _hideoutProfileId || _trackedHideout == null)
        {
            return null;
        }

        try
        {
            if (_showHideout.Value && _hideoutIndex is { Failed: false } &&
                _hideoutIndex.CaptureHideout() is { } cached)
            {
                return cached;
            }

            var snapshot = new HideoutRequirements();
            snapshot.Rebuild(_trackedHideout, null);
            return snapshot;
        }
        catch (Exception error)
        {
            if (!_raidHideoutFailureLogged)
            {
                _raidHideoutFailureLogged = true;
                Log.LogError($"Could not capture home hideout requirements for this raid.\n{error}");
            }

            return null;
        }
    }

    private void CaptureRaidHome(Profile pmc, Profile scav)
    {
        if (pmc == null || _raidHome?.Matches(pmc) == true)
        {
            return;
        }

        var sameDeparture = pmc.Id == _departingPmcId;
        var hideout = sameDeparture ? _departingHideout : null;
        var counts = sameDeparture ? _departingStash : null;
        hideout ??= CaptureHomeHideout(pmc);
        counts ??= CaptureHomeStash(pmc);

        ClearRaidHome();
        var quests = _menuIndex?.ProfileId == pmc.Id ? _menuIndex.CaptureQuests() : null;
        _raidHome = new RaidHome(pmc.Id, scav?.Id, counts, hideout, quests);
    }

    private Dictionary<MongoID, (int Total, int FoundInRaid)> CaptureHomeStash(Profile pmc)
    {
        var index = _menuIndex?.ProfileId == pmc.Id
            ? _menuIndex
            : _profiles.GetValue(pmc, profile => new ProfileIndex(profile));
        if (index.Failed)
        {
            return null;
        }

        try
        {
            var inventory = pmc.Inventory;
            return index.Counts.Capture(inventory?.Stash, inventory?.Equipment);
        }
        catch (Exception error)
        {
            _pending.Add(index);
            if (!_raidStashFailureLogged)
            {
                _raidStashFailureLogged = true;
                Log.LogError($"Could not capture home stash counts for this raid.\n{error}");
            }

            return null;
        }
    }

    private void ClearRaidHome()
    {
        _departingPmcId = null;
        _departingHideout = null;
        _departingStash = null;
        _raidHome = null;
    }

    [HarmonyPatch(typeof(TarkovApplication), nameof(TarkovApplication.LocalGameMatching),
        new[] { typeof(TimeAndWeatherSettings), typeof(bool), typeof(Il2CppSystem.Threading.CancellationToken) })]
    private static class RaidMatching
    {
        private static void Prefix(TarkovApplication __instance)
        {
            _plugin.CaptureDepartingHome(__instance.Session?.Profile);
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
