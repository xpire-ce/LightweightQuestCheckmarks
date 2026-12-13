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

[BepInPlugin(Id, "Lightweight Quest Checkmarks", "1.0.0")]
[BepInDependency(AqcId, BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency(ModSourceId, BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency(PriceModId, BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency(ConfigurationManagerId, BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency("com.SPT.core")]
public sealed partial class Plugin : BaseUnityPlugin
{
    private const string Id = "com.xpire.lightweightquestcheckmarks";
    private const string AqcId = "com.zgfuedkx.allquestscheckmarks";
    private const string TooltipPlaceholder = "Quest requirements";
    private static Plugin _plugin;

    private readonly ConditionalWeakTable<Profile, ProfileIndex> _profiles = new();
    private readonly ConditionalWeakTable<ItemController, ProfileIndex> _controllers = new();
    private readonly ConditionalWeakTable<QuestController, ProfileIndex> _questControllers = new();
    private readonly ConditionalWeakTable<Quest, ProfileIndex> _subscribedQuests = new();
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

    private static readonly AccessTools.FieldRef<QuestItemViewPanel, Image> Icon =
        AccessTools.FieldRefAccess<QuestItemViewPanel, Image>("_questIconImage");
    private static readonly AccessTools.FieldRef<QuestItemViewPanel, Sprite> QuestSprite =
        AccessTools.FieldRefAccess<QuestItemViewPanel, Sprite>("_questItemSprite");
    private static readonly AccessTools.FieldRef<QuestItemViewPanel, TextMeshProUGUI> Label =
        AccessTools.FieldRefAccess<QuestItemViewPanel, TextMeshProUGUI>("_questItemLabel");
    private static readonly AccessTools.FieldRef<QuestItemViewPanel, SimpleTooltip> Tooltip =
        AccessTools.FieldRefAccess<QuestItemViewPanel, SimpleTooltip>("_tooltip");
    private static readonly AccessTools.FieldRef<QuestItemViewPanel, string> TooltipText =
        AccessTools.FieldRefAccess<QuestItemViewPanel, string>("_tooltipText");
    private static readonly AccessTools.FieldRef<SimpleTooltip, TextMeshProUGUI> TooltipLabel =
        AccessTools.FieldRefAccess<SimpleTooltip, TextMeshProUGUI>("_label");
    private static readonly AccessTools.FieldRef<SimpleTooltip, float> TooltipDefaultWidth =
        AccessTools.FieldRefAccess<SimpleTooltip, float>("_defaultWidth");

    public static bool IsNeededForQuest(Profile profile, Item item)
    {
        var plugin = _plugin;
        if (plugin == null || profile == null || item == null || item.QuestItem ||
            (plugin._excludeCurrency.Value && item is Money) || !plugin._profiles.TryGetValue(profile, out var index))
        {
            return false;
        }

        return plugin._badgeByCategory[(int)index.GetQuestCategories(item)] != ProfileIndex.BadgeCategory.None;
    }

    private void Awake()
    {
        _showHideout = Config.Bind("Tooltip", "Show hideout requirements", false,
            "Show item requirements for unbuilt hideout levels on stash checkmarks.");
        _showHideout.SettingChanged += (_, _) => QueueHideoutUpdate();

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

    private static bool Eligible(EItemViewType type)
    {
        return type == EItemViewType.Inventory || type == EItemViewType.TradingPlayer ||
            type == EItemViewType.TradingSell;
    }

    private void Forget(QuestItemViewPanel panel)
    {
        if (panel != null && _views.Remove(panel, out var binding) && binding.Decorated)
        {
            var image = Icon(panel);
            if (image != null)
            {
                image.color = binding.OriginalColor;
                image.sprite = binding.OriginalSprite;
            }

            Tooltip(panel) = binding.OriginalTooltip;
            TooltipText(panel) = binding.OriginalTooltipText;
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
            controller?.Profile is not Profile profile || !_profiles.TryGetValue(profile, out var index) ||
            index.Failed)
        {
            return;
        }

        var item = view.Item;
        var home = _raidHome?.Matches(profile) == true ? _raidHome : null;
        var priority = _excludeCurrency.Value && item is Money
            ? ProfileIndex.BadgeCategory.None
            : _badgeByCategory[(int)index.GetBadgeCategories(item, home)];
        var binding = new Binding(view, index, item, home);
        if (priority == ProfileIndex.BadgeCategory.None || item.QuestItem || Icon(panel) == null)
        {
            _views[panel] = binding;
            return;
        }

        var image = Icon(panel);
        binding.OriginalColor = image.color;
        binding.OriginalSprite = image.sprite;
        binding.OriginalTooltip = Tooltip(panel);
        binding.OriginalTooltipText = TooltipText(panel);
        binding.Decorated = true;
        _views[panel] = binding;
        TooltipText(panel) = TooltipPlaceholder;
        image.sprite = QuestSprite(panel);
        if (!panel.gameObject.activeSelf)
        {
            if (Label(panel) != null)
            {
                Label(panel).gameObject.SetActive(false);
            }

            Tooltip(panel) = ui.Tooltip;
            panel.ShowGameObject();
        }

        image.color = BadgeColor(priority, item.MarkedAsSpawnedInSession);
    }

    private void InventoryChanged(ItemController controller, Item item)
    {
        if (item != null && _controllers.TryGetValue(controller, out var index) && !index.Failed)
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
        public bool Decorated { get; set; }
        public Color OriginalColor { get; set; }
        public Sprite OriginalSprite { get; set; }
        public SimpleTooltip OriginalTooltip { get; set; }
        public string OriginalTooltipText { get; set; }
    }

    private sealed class ConfigurationManagerAttributes
    {
        public Action<ConfigEntryBase> CustomDrawer;
    }

    [HarmonyPatch(typeof(TaskConditionCounter), nameof(TaskConditionCounter.Value), MethodType.Setter)]
    private static class QuestCounterChanged
    {
        private static void Prefix(TaskConditionCounter __instance, out int __state)
        {
            __state = __instance.Value;
        }

        private static void Postfix(TaskConditionCounter __instance, int __state)
        {
            if (__instance.Value != __state && __instance.Conditional is Quest quest)
            {
                QuestManaged.Changed(quest);
            }
        }
    }

    [HarmonyPatch(typeof(QuestController), MethodType.Constructor,
        new[] { typeof(Profile), typeof(InventoryController) })]
    private static class QuestControllerCreated
    {
        private static void Postfix(QuestController __instance, Profile __0, InventoryController __1)
        {
            var index = _plugin._profiles.GetValue(__0, profile => new ProfileIndex(profile));
            _plugin._questControllers.Add(__instance, index);
            if (__1 != null)
            {
                _plugin._controllers.Remove(__1);
                _plugin._controllers.Add(__1, index);
            }

        }
    }

    [HarmonyPatch(typeof(QuestController), "CreateConditionalList")]
    private static class QuestBookCreated
    {
        private static void Postfix(QuestController __instance)
        {
            if (_plugin._questControllers.TryGetValue(__instance, out var index) && !index.Failed)
            {
                index.UseBook(__instance.Quests);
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
            if (!_plugin._questControllers.TryGetValue(__instance, out var index) || index.Failed)
            {
                return;
            }

            if (!_plugin._subscribedQuests.TryGetValue(__0, out _))
            {
                _plugin._subscribedQuests.Add(__0, index);
                __0.OnConditionChanged += Changed;
                __0.OnStatusChanged += StatusChanged;
            }

            Changed(__0);
        }

        private static void StatusChanged(Quest quest, bool silent)
        {
            Changed(quest);
        }

        internal static void Changed(Quest quest)
        {
            if (_plugin != null && _plugin._subscribedQuests.TryGetValue(quest, out var index) && !index.Failed)
            {
                index.QuestChanged(quest);
                _plugin._pending.Add(index);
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

    [HarmonyPatch(typeof(InventoryController), nameof(InventoryController.Inventory), MethodType.Setter)]
    private static class InventoryReplaced
    {
        private static void Postfix(InventoryController __instance)
        {
            if (_plugin._controllers.TryGetValue(__instance, out var index) && !index.Failed)
            {
                _plugin._pending.Add(index);
            }
        }
    }

    [HarmonyPatch(typeof(ItemView), nameof(ItemView.SetQuestItemViewPanel))]
    private static class PanelBinding
    {
        private static void Prefix(ItemView __instance)
        {
            _plugin.Forget(__instance.QuestsItemViewPanel);
        }

        private static void Postfix(ItemView __instance, ItemController ___ItemController,
            ItemUiContext ___ItemUiContext)
        {
            if (_plugin._badgeBindingFailed)
            {
                return;
            }

            try
            {
                _plugin.Bind(__instance, ___ItemController as InventoryController, ___ItemUiContext);
            }
            catch (Exception error)
            {
                _plugin._badgeBindingFailed = true;
                _plugin.Logger.LogError($"Custom quest badge binding stopped for this session.\n{error}");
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

    [HarmonyPatch(typeof(QuestItemViewPanel), "CG_Awake")]
    private static class BadgeHovered
    {
        private static bool Prefix(QuestItemViewPanel __instance, out string __state)
        {
            __state = TooltipText(__instance);
            if (!_plugin._views.TryGetValue(__instance, out var binding) || !binding.Decorated)
            {
                return true;
            }

            if (binding.Index.Failed || _plugin._tooltipFailed)
            {
                TooltipText(__instance) = binding.OriginalTooltipText;
                return true;
            }

            var tooltip = Tooltip(__instance);
            if (tooltip == null)
            {
                return true;
            }

            try
            {
                _plugin.ShowBadgeTooltip(tooltip, binding);
                return false;
            }
            catch (Exception error)
            {
                _plugin._tooltipFailed = true;
                _plugin.Logger.LogError($"Custom quest tooltips stopped for this session. The game tooltip will be used.\n{error}");
                TooltipText(__instance) = binding.OriginalTooltipText;
                return true;
            }
        }

        private static void Finalizer(QuestItemViewPanel __instance, string __state)
        {
            TooltipText(__instance) = __state;
        }
    }

    private void ShowBadgeTooltip(SimpleTooltip tooltip, Binding binding)
    {
        QuestTooltipLayout layout = null;
        var label = TooltipLabel(tooltip);
        var defaultWidth = TooltipDefaultWidth(tooltip);
        if (label != null && defaultWidth > 0)
        {
            var scale = Mathf.Abs(label.rectTransform.lossyScale.x);
            var screenWidth = Screen.width / Mathf.Max(scale, 0.01f) - 24f;
            if (screenWidth > 48f)
            {
                layout = new QuestTooltipLayout(label, defaultWidth, screenWidth);
            }
        }

        var text = binding.Index.Describe(binding.Item,
            _futureQuestLimit.Value, _showFutureOverflow.Value, _showAvailableQuests.Value,
            _tooltipSeparator.Value, binding.Home,
            _showQuestSources.Value ? _questSource : null, layout, _questSpacing);
        if (!string.IsNullOrEmpty(text))
        {
            ShowCheckmarkTooltip(tooltip, text, layout?.Width);
        }
    }
}
