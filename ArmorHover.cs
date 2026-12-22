using EFT.InventoryLogic;
using EFT.UI.DragAndDrop;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace LightweightQuestCheckmarks;

public sealed partial class Plugin
{
    private sealed class ArmorHover
    {
        private readonly GridItemView _view;
        private readonly Vector4 _padding;
        private readonly bool _raycastTarget;
        private readonly int _sibling = -1;
        private bool _overBadge;
        private bool _overValue;

        public static ArmorHover Attach(ItemView view, QuestItemViewPanel panel, Item item)
        {
            if (view.TryCast<GridItemView>() is not { } grid ||
                (item.TryCast<ArmoredEquipment>() == null && item.TryCast<Vest>() == null))
            {
                return null;
            }

            return new ArmorHover(grid, panel);
        }

        private ArmorHover(GridItemView view, QuestItemViewPanel panel)
        {
            _view = view;
            var icon = panel._questIconImage;
            _padding = icon.raycastPadding;
            _raycastTarget = icon.raycastTarget;

            // Expand toward the item interior, leaving the durability line underneath.
            icon.raycastTarget = true;
            icon.raycastPadding = new Vector4(
                Mathf.Min(_padding.x, -6f), Mathf.Min(_padding.y, 0f),
                Mathf.Min(_padding.z, -3f), Mathf.Min(_padding.w, -6f));

            var proxy = view.ValuePointerEventsProxy;
            var badge = panel.transform;
            if (proxy == null || badge.parent == null || badge.parent.GetComponent<LayoutGroup>() != null)
            {
                return;
            }

            // Prefer the badge where the two graphics overlap, without moving either rectangle.
            var value = proxy.transform;
            while (value != null && value.parent != badge.parent)
            {
                value = value.parent;
            }

            if (value != null && value.GetSiblingIndex() > badge.GetSiblingIndex())
            {
                _sibling = badge.GetSiblingIndex();
                badge.SetSiblingIndex(value.GetSiblingIndex());
            }
        }

        public void Restore(QuestItemViewPanel panel)
        {
            if (panel._questIconImage != null)
            {
                panel._questIconImage.raycastPadding = _padding;
                panel._questIconImage.raycastTarget = _raycastTarget;
            }

            if (_sibling >= 0)
            {
                panel.transform.SetSiblingIndex(_sibling);
            }
        }

        public void EnterBadge()
        {
            if (_overValue)
            {
                _view.ValueProxyPointerExitHandler();
                _overValue = false;
            }

            _overBadge = true;
        }

        public void LeaveBadge()
        {
            _overBadge = false;
        }

        public bool EnterValue()
        {
            _overValue = !_overBadge;
            return _overValue;
        }

        public bool LeaveValue()
        {
            var closeValue = _overValue || !_overBadge;
            _overValue = false;
            return closeValue;
        }
    }

    private static ArmorHover GetArmorHover(QuestItemViewPanel panel)
    {
        if (_plugin != null && panel != null && _plugin._views.TryGetValue(panel, out var binding))
        {
            return binding.ArmorHover;
        }

        return null;
    }

    [HarmonyPatch(typeof(GridItemView), nameof(GridItemView.ValueProxyPointerEnterHandler))]
    private static class ArmorValueEntered
    {
        private static bool Prefix(GridItemView __instance)
        {
            return GetArmorHover(__instance.QuestsItemViewPanel)?.EnterValue() ?? true;
        }
    }

    [HarmonyPatch(typeof(GridItemView), nameof(GridItemView.ValueProxyPointerExitHandler))]
    private static class ArmorValueExited
    {
        private static bool Prefix(GridItemView __instance)
        {
            return GetArmorHover(__instance.QuestsItemViewPanel)?.LeaveValue() ?? true;
        }
    }

    [HarmonyPatch(typeof(QuestItemViewPanel), "_Awake_b__16_1")]
    private static class BadgeExited
    {
        private static void Prefix(QuestItemViewPanel __instance)
        {
            GetArmorHover(__instance)?.LeaveBadge();
        }
    }
}
