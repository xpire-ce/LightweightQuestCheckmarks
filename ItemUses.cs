using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading.Tasks;
using BepInEx.Configuration;
using EFT;
using EFT.Hideout;
using EFT.InventoryLogic;

namespace LightweightQuestCheckmarks;

public sealed partial class Plugin
{
    private ConfigEntry<bool> _showBarters;
    private ConfigEntry<bool> _showCrafts;
    private ConfigEntry<int> _barterLimit;
    private ConfigEntry<int> _craftLimit;
    private ConfigEntry<bool> _showUnlocks;
    private bool _bartersVisible;
    private bool _craftsVisible;
    private bool UsesEnabled => _bartersVisible || _craftsVisible;
    private bool _questBookReady;
    private bool _usesRequested;
    private Task<Dictionary<string, IngredientUses>> _usesRequest;
    private Dictionary<MongoID, IngredientUses> _uses;

    private void BindItemUses()
    {
        _showBarters = Config.Bind("Uses", "Show barters", false, new ConfigDescription(
            "Show trader barters that use the item.",
            tags: new object[] { new ConfigurationManagerAttributes { Order = 4 } }));

        _showCrafts = Config.Bind("Uses", "Show crafts", false, new ConfigDescription(
            "Show hideout crafts that consume the item.",
            tags: new object[] { new ConfigurationManagerAttributes { Order = 3 } }));

        _barterLimit = Config.Bind("Uses", "Barter limit", 4, new ConfigDescription(
            "Maximum barter rows per tooltip. Set to 0 to hide barters.", new AcceptableValueRange<int>(0, 20),
            new ConfigurationManagerAttributes { Order = 2 }));

        _craftLimit = Config.Bind("Uses", "Craft limit", 4, new ConfigDescription(
            "Maximum craft rows per tooltip. Set to 0 to hide crafts.", new AcceptableValueRange<int>(0, 20),
            new ConfigurationManagerAttributes { Order = 1 }));

        _showUnlocks = Config.Bind("Uses", "Show unlock requirements", false, new ConfigDescription(
            "Show the trader or station level on barter and craft rows, plus the quest if you still need it.",
            tags: new object[] { new ConfigurationManagerAttributes { Order = 0 } }));

        void UpdateUses()
        {
            var barters = _showBarters.Value && _barterLimit.Value > 0;
            var crafts = _showCrafts.Value && _craftLimit.Value > 0;
            if (barters == _bartersVisible && crafts == _craftsVisible)
            {
                return;
            }

            _bartersVisible = barters;
            _craftsVisible = crafts;
            _refreshAllBadges = true;
            RequestUsesIfEnabled();
        }

        UpdateUses();
        _showBarters.SettingChanged += (_, _) => UpdateUses();
        _showCrafts.SettingChanged += (_, _) => UpdateUses();
        _barterLimit.SettingChanged += (_, _) => UpdateUses();
        _craftLimit.SettingChanged += (_, _) => UpdateUses();
    }

    private static string AddUnlock(string location, ItemUse use, bool craft, Func<string, bool, bool> questDone)
    {
        if (use.Level > 0)
        {
            location += " <color=#72C8FF>" + (craft ? "Lv. " : "LL") + use.Level + "</color>";
        }

        if (string.IsNullOrEmpty(use.QuestId) || questDone(use.QuestId, use.QuestStarted))
        {
            return location;
        }

        var key = use.QuestId + " name";
        var name = key.Localized(null);
        if (string.IsNullOrWhiteSpace(name) || name == key)
        {
            name = string.IsNullOrWhiteSpace(use.QuestName) || use.QuestName == key ? "Quest" : use.QuestName;
        }

        return location + ", <color=#F0997B>" + Escape(name) + "</color>";
    }

    private static string Escape(string value)
    {
        return value.Replace('<', '‹').Replace('>', '›');
    }

    private void RequestUsesIfEnabled()
    {
        if (_questBookReady && UsesEnabled && !_usesRequested)
        {
            _usesRequested = true;
            _usesRequest = DownloadCatalogue<Dictionary<string, IngredientUses>>("/lightweight-quest-checkmarks/uses");
        }
    }

    private void ReceiveUses()
    {
        if (_usesRequest?.IsCompleted != true)
        {
            return;
        }

        var request = _usesRequest;
        _usesRequest = null;
        try
        {
            var response = request.GetAwaiter().GetResult();
            var index = new Dictionary<MongoID, IngredientUses>(response.Count);
            foreach (var pair in response)
            {
                if (pair.Value != null && ProfileIndex.IsTemplateId(pair.Key))
                {
                    index[(MongoID)pair.Key] = pair.Value;
                }
            }

            _uses = index;
            _refreshAllBadges = UsesEnabled || _refreshAllBadges;
        }
        catch (Exception error)
        {
            Log.LogWarning($"Barter and craft catalogue unavailable. {error.GetBaseException().Message}");
        }
    }

    private (List<ItemUse> Barters, List<ItemUse> Crafts) FindUses(Item item)
    {
        if (!UsesEnabled || _uses == null || !_uses.TryGetValue(item.TemplateId, out var uses))
        {
            return default;
        }

        return (_bartersVisible ? uses.Barters : null, _craftsVisible ? uses.Crafts : null);
    }

    private ProfileIndex.BadgeCategory ResolveBadge(ProfileIndex index, Item item, RaidHome home)
    {
        if (index.Failed || (_excludeCurrency.Value && item.TryCast<Money>() != null))
        {
            return ProfileIndex.BadgeCategory.None;
        }

        var categories = index.GetBadgeCategories(item, home, _showHideout.Value);
        var priority = _badgeByCategory[(int)categories];
        if (priority != ProfileIndex.BadgeCategory.None)
        {
            if (!_mergeMainTasks.Value && priority != ProfileIndex.BadgeCategory.Hideout &&
                _badgeByCategory[(int)index.GetMainCategories(item)] == priority)
            {
                return ProfileIndex.BadgeCategory.Main;
            }

            return priority;
        }

        var uses = FindUses(item);
        if (uses.Barters?.Count > 0 || uses.Crafts?.Count > 0)
        {
            return ProfileIndex.BadgeCategory.Uses;
        }

        return ProfileIndex.BadgeCategory.None;
    }

    internal static void AppendUses(StringBuilder text, List<ItemUse> uses, bool craft, int limit,
        (string Start, string End) detail, QuestTooltipLayout layout = null, Func<string, string> sourceLookup = null,
        Func<string, bool, bool> questDone = null)
    {
        if (uses == null || uses.Count == 0 || limit <= 0)
        {
            return;
        }

        text.AppendLine().AppendLine().Append(craft ? "<color=#C5C9CD><b>Crafts</b></color>" :
            "<color=#C5C9CD><b>Barters</b></color>");
        for (var i = 0; i < Math.Min(uses.Count, limit); i++)
        {
            var use = uses[i];
            var key = use.Product + " Name";
            var name = key.Localized(null);
            if (string.IsNullOrWhiteSpace(name) || name == key)
            {
                name = string.IsNullOrWhiteSpace(use.Name) ? "Unknown item" : use.Name;
            }

            text.AppendLine();
            var rowStart = text.Length;
            text.Append("  <color=#FFFFFF><b>").AppendQuantity((float)use.Quantity).Append("</b></color>");
            if (use.IsResource)
            {
                text.Append(use.Quantity == 1 ? " resource unit" : " resource units");
            }

            text.Append(detail.Start).Append("<color=#FFFFFF>").Append(Escape(name));
            if (use.Output > 1)
            {
                text.Append(" ×").AppendQuantity(use.Output);
            }

            text.Append("</color>").Append(detail.End);

            var location = use.Location;
            if (craft && int.TryParse(location, NumberStyles.Integer, CultureInfo.InvariantCulture, out var area))
            {
                location = ((EAreaType)area).LocalizeAreaName();
            }

            var source = sourceLookup != null && !string.IsNullOrEmpty(use.OfferId)
                ? sourceLookup(use.OfferId)
                : null;
            var showLocation = !string.IsNullOrWhiteSpace(location) && !SameSource(location, source);
            location = Escape(location ?? "");
            if (questDone != null && (use.Level > 0 || use.QuestId != null))
            {
                location = AddUnlock(location, use, craft, questDone);
                showLocation = true;
            }

            if (showLocation)
            {
                text.Append(detail.Start).Append(location).Append(detail.End);
            }

            if (source != null)
            {
                QuestTooltipLayout.AppendOrQueueSource(text, rowStart, source, detail, layout, keepVisible: true);
            }
        }

        if (uses.Count > limit)
        {
            text.AppendLine().Append("  +").AppendQuantity(uses.Count - limit).Append(" more");
        }
    }

    private static bool SameSource(string location, string source)
    {
        return source != null && string.Equals(location.Trim(), source.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}
