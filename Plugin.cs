using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using BepInEx;
using BepInEx.Configuration;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using EFT.UI.DragAndDrop;
using HarmonyLib;
using UnityEngine;

namespace LightweightQuestCheckmarks;

[BepInPlugin(Id, "Lightweight Quest Checkmarks", "2.0.0")]
[BepInDependency(AqcId, BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency(ModSourceId, BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency(PriceModId, BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency(ConfigurationManagerId, BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency("com.SPT.core")]
public sealed partial class Plugin : BaseUnityPlugin
{
    private const string Id = "com.xpire.lightweightquestcheckmarks";
    private const string AqcId = "com.zgfuedkx.allquestscheckmarks";
    private static Plugin _plugin;

    private readonly ConditionalWeakTable<Profile, ProfileIndex> _profiles = new();
    private HashSet<ProfileIndex> _pending = new();
    private HashSet<ProfileIndex> _updating = new();
    private readonly List<ItemView> _repaint = new();
    private bool _repaintFailureLogged;
    private bool _indexFailureLogged;
    private Harmony _harmony;
    private ConfigEntry<int> _futureQuestLimit;
    private ConfigEntry<bool> _showAvailableQuests;
    private ConfigEntry<bool> _showFutureOverflow;
    private ConfigEntry<bool> _excludeCurrency;
    private bool _refreshCurrencyBadges;
    private ConfigEntry<string> _tooltipSeparator;
    private (string AfterHeading, string BetweenQuests) _questSpacing;

    public static bool IsNeededForQuest(Profile profile, Item item)
    {
        var plugin = _plugin;
        if (plugin == null || profile == null || item == null || item.QuestItem ||
            (plugin._excludeCurrency.Value && item is Money) || !plugin._profiles.TryGetValue(profile, out var index))
        {
            return false;
        }

        var categories = index.GetQuestCategories(item);
        return !index.Failed && plugin._badgeByCategory[(int)categories] != ProfileIndex.BadgeCategory.None;
    }

    private void Awake()
    {
        _showHideout = Config.Bind("Tooltip", "Show hideout requirements", false,
            "Show item requirements for unbuilt hideout levels in the stash and in raid.");
        _showHideout.SettingChanged += (_, _) =>
        {
            QueueHideoutUpdate();
            _refreshAllBadges = true;
        };

        _futureQuestLimit = Config.Bind("Tooltip", "Future quest limit", 5, new ConfigDescription(
            "Maximum locked quests shown under Upcoming. Set to 0 to hide locked quests from tooltips and badges.",
            new AcceptableValueRange<int>(0, 20)));

        _showAvailableQuests = Config.Bind("Tooltip", "Show available quests", true,
            "Show quests you can accept now under Upcoming.");

        _showFutureOverflow = Config.Bind("Tooltip", "Show hidden future quest count", true,
            "Show the number of additional future quests when the future quest limit is above zero.");

        _excludeCurrency = Config.Bind("Checkmarks", "Exclude currency", false,
            "Hide Lightweight Quest Checkmarks badges on currency.");
        _excludeCurrency.SettingChanged += (_, _) => _refreshCurrencyBadges = true;

        BindBadgeOrder();

        _tooltipSeparator = Config.Bind("Tooltip", "Detail separator", "Middle dot", new ConfigDescription(
            "How to separate details in checkmark tooltips. Applies the next time you hover.",
            new AcceptableValueList<string>("Middle dot", "Larger dot", "Vertical line", "Parentheses", "Line break")));

        var spacing = Config.Bind("Tooltip", "Quest spacing", 12, new ConfigDescription(
            "Extra spacing between quests as a percentage of the font size. Section headings get a slightly larger gap.",
            new AcceptableValueRange<int>(0, 30)));

        void UpdateSpacing()
        {
            var amount = spacing.Value;
            _questSpacing = amount == 0 ? default : (
                $"<line-height={amount + amount / 2}%>\n</line-height>",
                $"<line-height={amount}%>\n</line-height>");
        }

        UpdateSpacing();
        spacing.SettingChanged += (_, _) => UpdateSpacing();

        BindBadgeColors();
        BindItemUses();
        _harmony = new Harmony(Id);

        var panelShow = AccessTools.Method(typeof(QuestItemViewPanel), nameof(QuestItemViewPanel.Show),
            new[] { typeof(Profile), typeof(Item), typeof(SimpleTooltip) });
        var existing = Harmony.GetPatchInfo(panelShow);
        if (BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey(AqcId))
        {
            const string reason = "LQC is inactive because All Quests Checkmarks is installed. Remove AQC and restart to use LQC.";
            BindInactiveStatus(reason);
            Logger.LogWarning(reason);
            BindQuestSources();
            return;
        }

        if (existing != null && existing.Prefixes.Count > 0)
        {
            const string reason = "LQC is inactive because another mod already patches the quest panel.";
            BindInactiveStatus(reason);
            Logger.LogWarning(reason);
            BindQuestSources();
            return;
        }

        _plugin = this;
        try
        {
            _harmony.PatchAll(typeof(Plugin).Assembly);
            BindPriceTooltipSpacing();
        }
        catch (Exception error)
        {
            _harmony.UnpatchSelf();
            _plugin = null;
            BindInactiveStatus("LQC is inactive because its game hooks could not be installed.");
            Logger.LogError(error);
        }

        BindQuestSources();
    }

    private void BindInactiveStatus(string reason)
    {
        var drawer = new ConfigurationManagerAttributes { CustomDrawer = _ => GUILayout.Label(reason) };
        Config.Bind("Status", "Activation", false, new ConfigDescription(reason, tags: new object[] { drawer }));
    }

    private void OnDestroy()
    {
        _menuIndex?.Disconnect();
        _raidIndex?.Disconnect();
        _menuIndex = null;
        _raidIndex = null;
        _harmony?.UnpatchSelf();
        ClearRaidHome();
        if (_plugin == this)
        {
            StopTrackingHideout();
            _plugin = null;
        }
    }

    private void LateUpdate()
    {
        ReceiveCatalogues();
        ReceiveUses();
        if (_pending.Count > 0 || _refreshAllBadges || _refreshCurrencyBadges)
        {
            var refreshAllBadges = _refreshAllBadges;
            _refreshAllBadges = false;
            (_pending, _updating) = (_updating, _pending);
            foreach (var index in _updating)
            {
                if (index.Failed)
                {
                    continue;
                }

                HashSet<MongoID> changed;
                try
                {
                    changed = index.ApplyChanges();
                }
                catch (Exception error)
                {
                    index.StopUpdates();
                    if (!_indexFailureLogged)
                    {
                        _indexFailureLogged = true;
                        Logger.LogError($"Quest checkmark indexing stopped for this profile. Reload the profile to retry.\n{error}");
                    }
                    continue;
                }

                if (refreshAllBadges || changed.Count == 0)
                {
                    continue;
                }

                foreach (var binding in _views.Values)
                {
                    if (binding.Index == index && changed.Contains(binding.Item.TemplateId) &&
                        binding.View != null && binding.View.isActiveAndEnabled)
                    {
                        _repaint.Add(binding.View);
                    }
                }
            }

            _updating.Clear();
            if (refreshAllBadges || _refreshCurrencyBadges)
            {
                _refreshCurrencyBadges = false;
                foreach (var binding in _views.Values)
                {
                    if (refreshAllBadges || binding.Item is Money)
                    {
                        _repaint.Add(binding.View);
                    }
                }
            }

            foreach (var view in _repaint)
            {
                if (view == null || !view.isActiveAndEnabled)
                {
                    continue;
                }

                try
                {
                    view.SetQuestItemViewPanel();
                }
                catch (Exception error)
                {
                    if (!_repaintFailureLogged)
                    {
                        _repaintFailureLogged = true;
                        Logger.LogError($"Quest checkmark repaint failed. Further repaint errors are suppressed this session.\n{error}");
                    }
                }
            }

            _repaint.Clear();
        }

    }

    private sealed class ConfigurationManagerAttributes
    {
        public Action<ConfigEntryBase> CustomDrawer;
        public int Order;
    }
}
