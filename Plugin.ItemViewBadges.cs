using System;
using System.Collections.Generic;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using EFT.UI.DragAndDrop;
using HarmonyLib;
using TMPro;
using UnityEngine;

namespace LightweightQuestCheckmarks;

public sealed partial class Plugin
{
    private const string TooltipPlaceholder = "Quest requirements";

    private readonly Dictionary<QuestItemViewPanel, Binding> _views = new();
    private bool _tooltipFailed;
    private bool _badgeBindingFailed;

    private static readonly AccessTools.FieldRef<QuestItemViewPanel, SimpleTooltip> Tooltip =
        AccessTools.FieldRefAccess<QuestItemViewPanel, SimpleTooltip>("_tooltip");
    private static readonly AccessTools.FieldRef<QuestItemViewPanel, string> TooltipText =
        AccessTools.FieldRefAccess<QuestItemViewPanel, string>("_tooltipText");
    private static readonly AccessTools.FieldRef<SimpleTooltip, TextMeshProUGUI> TooltipLabel =
        AccessTools.FieldRefAccess<SimpleTooltip, TextMeshProUGUI>("_label");
    private static readonly AccessTools.FieldRef<SimpleTooltip, float> TooltipDefaultWidth =
        AccessTools.FieldRefAccess<SimpleTooltip, float>("_defaultWidth");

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
        var priority = ResolveBadge(index, item, home);
        var binding = new Binding(view, index, item, home);
        if (priority == ProfileIndex.BadgeCategory.None || item.QuestItem || panel._questIconImage == null)
        {
            _views[panel] = binding;
            return;
        }

        var image = panel._questIconImage;
        binding.OriginalColor = image.color;
        binding.OriginalSprite = image.sprite;
        binding.OriginalTooltip = Tooltip(panel);
        binding.OriginalTooltipText = TooltipText(panel);
        binding.ArmorHover = ArmorHover.Attach(view, panel, item);
        binding.Decorated = true;
        _views[panel] = binding;

        TooltipText(panel) = TooltipPlaceholder;
        var foundInRaid = item.MarkedAsSpawnedInSession;
        image.sprite = priority == ProfileIndex.BadgeCategory.Uses ? panel._foundInRaidSprite : panel._questItemSprite;

        if (!panel.gameObject.activeSelf)
        {
            if (panel._questItemLabel != null)
            {
                panel._questItemLabel.gameObject.SetActive(false);
            }

            Tooltip(panel) = ui.Tooltip;
            panel.ShowGameObject();
        }

        image.color = BadgeColor(priority, foundInRaid, binding.OriginalColor);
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
                binding.ArmorHover?.EnterBadge();
                _plugin.ShowBadgeTooltip(tooltip, binding);
                return false;
            }
            catch (Exception error)
            {
                binding.ArmorHover?.LeaveBadge();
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

        var showSources = _showQuestSources.Value;
        var text = binding.Index.Describe(binding.Item,
            _futureQuestLimit.Value, _showFutureOverflow.Value, _showAvailableQuests.Value,
            _tooltipSeparator.Value, binding.Home, _showHideout.Value,
            showSources ? _questSource : null, layout, _questSpacing, _questHeadingColors,
            FindUses(binding.Item), (_barterLimit.Value, _craftLimit.Value), showSources ? _barterSource : null);
        if (!string.IsNullOrEmpty(text))
        {
            ShowCheckmarkTooltip(tooltip, text, layout?.Width);
        }
    }
}
