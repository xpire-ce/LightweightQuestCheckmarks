using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using BepInEx;
using BepInEx.Configuration;
using EFT;
using EFT.InventoryLogic;
using EFT.Quests;
using EFT.UI;
using EFT.UI.DragAndDrop;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace LightweightQuestCheckmarks;

[BepInPlugin(Id, "Lightweight Quest Checkmarks", "2.0.1")]
[BepInDependency(AqcId, BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency(ModSourceId, BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency(PriceModId, BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency(ConfigurationManagerId, BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency("com.sptushonka.core")]
public sealed partial class Plugin : BasePlugin
{
    private const string Id = "com.xpire.lightweightquestcheckmarks";
    private const string AqcId = "com.zgfuedkx.allquestscheckmarks";
    private const string TooltipPlaceholder = "Quest requirements";
    private static Plugin _plugin;

    private ProfileIndex _menuIndex;
    private ProfileIndex _raidIndex;

    private readonly ConditionalWeakTable<Profile, ProfileIndex> _profiles = new();
    private readonly Dictionary<QuestItemViewPanel, Binding> _views = new();
    private HashSet<ProfileIndex> _pending = new();
    private HashSet<ProfileIndex> _updating = new();
    private readonly List<ItemView> _repaint = new();
    private bool _repaintFailureLogged;
    private bool _indexFailureLogged;
    private bool _tooltipFailed;
    private bool _badgeBindingFailed;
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
        if (plugin == null || profile == null || item == null ||
            (plugin._excludeCurrency.Value && item.TryCast<Money>() != null) || !plugin._profiles.TryGetValue(profile, out var index))
        {
            return false;
        }

        var categories = item.QuestItem ? index.GetMainCategories(item) : index.GetQuestCategories(item);
        return !index.Failed && plugin._badgeByCategory[(int)categories] != ProfileIndex.BadgeCategory.None;
    }

    public override void Load()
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
            new[] { typeof(QuestController), typeof(Item), typeof(SimpleTooltip), typeof(Il2CppSystem.Action) });
        var existing = Harmony.GetPatchInfo(panelShow);
        if (IL2CPPChainloader.Instance.Plugins.ContainsKey(AqcId))
        {
            const string reason = "LQC is inactive because All Quests Checkmarks is installed. Remove AQC and restart to use LQC.";
            BindInactiveStatus(reason);
            Log.LogWarning(reason);
            BindQuestSources();
            return;
        }

        if (existing != null && existing.Prefixes.Count > 0)
        {
            const string reason = "LQC is inactive because another mod already patches the quest panel.";
            BindInactiveStatus(reason);
            Log.LogWarning(reason);
            BindQuestSources();
            return;
        }

        _plugin = this;
        AddComponent<UpdateRunner>();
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
            Log.LogError(error);
        }

        BindQuestSources();
    }

    private void BindInactiveStatus(string reason)
    {
        var drawer = new ConfigurationManagerAttributes { CustomDrawer = _ => GUILayout.Label(reason) };
        Config.Bind("Status", "Activation", false, new ConfigDescription(reason, tags: new object[] { drawer }));
    }

    public sealed class UpdateRunner : MonoBehaviour
    {
        public UpdateRunner(IntPtr pointer) : base(pointer)
        {
        }

        public void LateUpdate()
        {
            _plugin?.LateUpdate();
        }

        public void OnDestroy()
        {
            _plugin?.Shutdown();
        }
    }

    private void Shutdown()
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
                        Log.LogError($"Quest checkmark indexing stopped for this profile. Reload the profile to retry.\n{error}");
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
                    if (refreshAllBadges || binding.Item?.TryCast<Money>() != null)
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
                        Log.LogError($"Quest checkmark repaint failed. Further repaint errors are suppressed this session.\n{error}");
                    }
                }
            }

            _repaint.Clear();
        }

    }

    private static bool Eligible(EItemViewType type)
    {
        return type == EItemViewType.Inventory || type == EItemViewType.TradingPlayer ||
            type == EItemViewType.TradingSell;
    }

    private void Forget(QuestItemViewPanel panel)
    {
        if (panel != null && _views.Remove(panel, out var binding) && binding.Decorated)
        {
            binding.ArmorHover?.Restore(panel);
            var image = panel._questIconImage;
            if (image != null)
            {
                image.color = binding.OriginalColor;
                image.sprite = binding.OriginalSprite;
            }

            panel._tooltip = binding.OriginalTooltip;
            panel._tooltipText = binding.OriginalTooltipText;
        }
    }

    private void Bind(ItemView view, InventoryController controller, ItemUiContext ui)
    {
        var panel = view.QuestsItemViewPanel;
        var context = view.ItemContext;
        if (panel == null || context == null || ui == null || view.Item == null ||
            !Eligible(context.ViewType) || context.RootContext is not { } rootContext ||
            !Eligible(rootContext.ViewType) ||
            !context.HasViewComponent(EItemViewComponent.QuestItem) ||
            controller?.Profile?.TryCast<Profile>() is not { } profile || !_profiles.TryGetValue(profile, out var index) ||
            index.Failed)
        {
            return;
        }

        var item = view.Item;
        var home = _raidHome?.Matches(profile) == true ? _raidHome : null;
        var priority = ResolveBadge(index, item, home);
        var binding = new Binding(view, index, item, home);
        var stockQuestItem = item.QuestItem &&
            _badgeByCategory[(int)index.GetMainCategories(item)] == ProfileIndex.BadgeCategory.None;
        if (priority == ProfileIndex.BadgeCategory.None || stockQuestItem || panel._questIconImage == null)
        {
            _views[panel] = binding;
            return;
        }

        var image = panel._questIconImage;
        binding.OriginalColor = image.color;
        binding.OriginalSprite = image.sprite;
        binding.OriginalTooltip = panel._tooltip;
        binding.OriginalTooltipText = panel._tooltipText;
        binding.ArmorHover = ArmorHover.Attach(view, panel, item);
        binding.Decorated = true;
        _views[panel] = binding;

        panel._tooltipText = TooltipPlaceholder;
        var foundInRaid = item.MarkedAsSpawnedInSession;
        image.sprite = priority == ProfileIndex.BadgeCategory.Uses ? panel._foundInRaidSprite : panel._questItemSprite;

        if (!panel.gameObject.activeSelf)
        {
            if (panel._questItemLabel != null)
            {
                panel._questItemLabel.gameObject.SetActive(false);
            }

            panel._tooltip = ui.Tooltip;
            panel.ShowGameObject();
        }

        image.color = BadgeColor(priority, foundInRaid, binding.OriginalColor);
    }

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

    private struct Binding
    {
        public Binding(ItemView view, ProfileIndex index, Item item, RaidHome home)
        {
            View = view;
            Index = index;
            Item = item;
            Home = home;
        }

        public ItemView View { get; }
        public ProfileIndex Index { get; }
        public Item Item { get; }
        public RaidHome Home { get; }
        public ArmorHover ArmorHover { get; set; }
        public bool Decorated { get; set; }
        public Color OriginalColor { get; set; }
        public Sprite OriginalSprite { get; set; }
        public SimpleTooltip OriginalTooltip { get; set; }
        public string OriginalTooltipText { get; set; }
    }

    private sealed class ConfigurationManagerAttributes
    {
        public Action<ConfigEntryBase> CustomDrawer;
        public int Order;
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
                index.UseBook(__result?.TryCast<QuestBook>() ?? __instance.Quests);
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

    [HarmonyPatch(typeof(ItemView), nameof(ItemView.SetQuestItemViewPanel))]
    private static class PanelBinding
    {
        private static void Prefix(ItemView __instance)
        {
            _plugin.Forget(__instance.QuestsItemViewPanel);
        }

        private static void Postfix(ItemView __instance)
        {
            if (_plugin._badgeBindingFailed)
            {
                return;
            }

            try
            {
                _plugin.Bind(__instance, __instance.ItemController?.TryCast<InventoryController>(),
                    __instance.ItemUiContext);
            }
            catch (Exception error)
            {
                _plugin._badgeBindingFailed = true;
                _plugin.Log.LogError($"Custom quest badge binding stopped for this session.\n{error}");
            }
        }
    }

    [HarmonyPatch(typeof(ItemView), nameof(ItemView.Kill))]
    private static class ViewReleased
    {
        private static void Prefix(ItemView __instance)
        {
            _plugin.Forget(__instance.QuestsItemViewPanel);
        }
    }

    [HarmonyPatch(typeof(QuestItemViewPanel), "_Awake_b__16_0")]
    private static class BadgeHovered
    {
        private static bool Prefix(QuestItemViewPanel __instance, out string __state)
        {
            __state = __instance._tooltipText;
            if (!_plugin._views.TryGetValue(__instance, out var binding) || !binding.Decorated)
            {
                return true;
            }

            if (binding.Index.Failed || _plugin._tooltipFailed)
            {
                __instance._tooltipText = binding.OriginalTooltipText;
                return true;
            }

            var tooltip = __instance._tooltip;
            if (tooltip == null)
            {
                return true;
            }

            try
            {
                binding.ArmorHover?.EnterBadge();
                _plugin.ShowBadgeTooltip(tooltip, binding);
                __instance._tooltipShown = true;
                return false;
            }
            catch (Exception error)
            {
                binding.ArmorHover?.LeaveBadge();
                _plugin._tooltipFailed = true;
                _plugin.Log.LogError($"Custom quest tooltips stopped for this session. The game tooltip will be used.\n{error}");
                __instance._tooltipText = binding.OriginalTooltipText;
                return true;
            }
        }

        private static void Finalizer(QuestItemViewPanel __instance, string __state)
        {
            __instance._tooltipText = __state;
        }
    }

    private void ShowBadgeTooltip(SimpleTooltip tooltip, Binding binding)
    {
        QuestTooltipLayout layout = null;
        var label = tooltip._label;
        var defaultWidth = tooltip._defaultWidth;
        if (label != null && defaultWidth > 0)
        {
            var scale = Mathf.Abs(label.rectTransform.lossyScale.x);
            var screenWidth = Screen.width / Mathf.Max(scale, 0.01f) - 24f;
            if (screenWidth > 48f)
            {
                layout = new QuestTooltipLayout(label, defaultWidth, screenWidth);
            }
        }

        var showSources = _showQuestSources.Value;
        var text = binding.Index.Describe(binding.Item,
            _futureQuestLimit.Value, _showFutureOverflow.Value, _showAvailableQuests.Value,
            _tooltipSeparator.Value, binding.Home, _showHideout.Value,
            showSources ? _questSource : null, layout, _questSpacing, _questHeadingColors, _mergeMainTasks.Value,
            FindUses(binding.Item), (_barterLimit.Value, _craftLimit.Value), showSources ? _barterSource : null);
        if (!string.IsNullOrEmpty(text))
        {
            ShowCheckmarkTooltip(tooltip, text, layout?.Width);
        }
    }
}
