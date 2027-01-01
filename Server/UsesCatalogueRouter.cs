using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Utils;

namespace LightweightQuestCheckmarks;

[Injectable]
public sealed class UsesCatalogueRouter(JsonUtil json, TradersTable traders, HideoutTable hideout, TemplateTable templates)
    : StaticRouter(json,
    [
        new RouteAction("/lightweight-quest-checkmarks/uses", (_, _, _, _, _) =>
            new ValueTask<object>(json.Serialize(Build(traders, hideout, templates))!))
    ])
{
    private static Dictionary<string, IngredientUses> Build(TradersTable traders, HideoutTable hideout,
        TemplateTable templates)
    {
        var index = new Dictionary<string, IngredientUses>(StringComparer.Ordinal);
        foreach (var trader in traders.Values)
        {
            var assort = trader.Assort;
            if (assort?.Items == null || assort.BarterScheme == null)
            {
                continue;
            }

            foreach (var item in assort.Items)
            {
                if (!assort.BarterScheme.TryGetValue(item.Id, out var offers))
                {
                    continue;
                }

                foreach (var offer in offers)
                {
                    var ingredients = offer.Where(entry => entry.Count is > 0 && !IsMoney(entry.Template))
                        .GroupBy(entry => entry.Template);
                    foreach (var ingredient in ingredients)
                    {
                        var use = CreateUse(templates, item.Template, ingredient.Sum(entry => entry.Count!.Value),
                            trader.Base?.Nickname, 1);
                        use.OfferId = item.Id.ToString();
                        use.Level = assort.LoyalLevelItems?.GetValueOrDefault(item.Id) ?? 0;
                        SetQuestLock(use, trader, item.Id, templates);
                        AddUse(GetUses(index, ingredient.Key).Barters ??= new(), use);
                    }
                }
            }
        }

        var recipeQuests = FindRecipeQuests(templates);
        foreach (var recipe in hideout.Production?.Recipes ?? [])
        {
            if (recipe.Requirements == null)
            {
                continue;
            }

            var ingredients = recipe.Requirements
                .Where(entry => entry.TemplateId.HasValue && !IsMoney(entry.TemplateId.Value) &&
                    ((entry.Type == "Item" && entry.Count > 0) || (entry.Type == "Resource" && entry.Resource > 0)))
                .GroupBy(entry => (Template: entry.TemplateId!.Value, IsResource: entry.Type == "Resource"));

            foreach (var ingredient in ingredients)
            {
                var quantity = ingredient.Sum(entry => ingredient.Key.IsResource
                    ? (double)entry.Resource!.Value
                    : entry.Count!.Value);
                var use = CreateUse(templates, recipe.EndProduct, quantity, ((int)recipe.AreaType).ToString(), recipe.Count);
                use.IsResource = ingredient.Key.IsResource;
                use.Level = recipe.Requirements.FirstOrDefault(entry => entry.Type == "Area" &&
                    entry.AreaType == (int?)recipe.AreaType)?.RequiredLevel ?? 0;

                var recipeKey = (recipe.EndProduct.ToString(), use.Location, use.Level);
                if (recipe.Requirements.Any(entry => entry.Type == "QuestComplete") &&
                    recipeQuests.TryGetValue(recipeKey, out var unlock))
                {
                    SetQuest(use, unlock.Quest, templates);
                    use.QuestStarted = unlock.Started;
                }

                AddUse(GetUses(index, ingredient.Key.Template).Crafts ??= new(), use);
            }
        }

        return index;
    }

    // Recipes only say they are quest locked. The quest reward says which quest.
    private static Dictionary<(string Product, string Area, int Level), (MongoId Quest, bool Started)> FindRecipeQuests(
        TemplateTable templates)
    {
        var unlocks = new Dictionary<(string Product, string Area, int Level), (MongoId Quest, bool Started)>();
        foreach (var quest in templates.Quests)
        {
            foreach (var rewards in quest.Value.Rewards ?? [])
            {
                var started = rewards.Key == "Started";
                foreach (var reward in rewards.Value.Where(entry => entry.Type == RewardType.ProductionScheme))
                {
                    foreach (var item in reward.Items ?? [])
                    {
                        var key = (item.Template.ToString(), reward.TraderId?.ToString() ?? "", reward.LoyaltyLevel ?? 0);
                        if (!unlocks.ContainsKey(key) || !started)
                        {
                            unlocks[key] = (quest.Key, started);
                        }
                    }
                }
            }
        }

        return unlocks;
    }

    private static void SetQuestLock(ItemUse use, Trader trader, MongoId offer, TemplateTable templates)
    {
        foreach (var status in new[] { "success", "started" })
        {
            if (trader.QuestAssort?.GetValueOrDefault(status)?.TryGetValue(offer, out var quest) == true)
            {
                SetQuest(use, quest, templates);
                use.QuestStarted = status == "started";
                return;
            }
        }
    }

    private static void SetQuest(ItemUse use, MongoId quest, TemplateTable templates)
    {
        use.QuestId = quest.ToString();
        use.QuestName = templates.Quests.GetValueOrDefault(quest)?.Name;
    }

    private static void AddUse(List<ItemUse> uses, ItemUse use)
    {
        var index = uses.FindIndex(entry => entry.OfferId == use.OfferId && entry.Product == use.Product &&
            entry.Location == use.Location && entry.IsResource == use.IsResource &&
            entry.Quantity == use.Quantity && entry.Output == use.Output);

        if (index < 0)
        {
            uses.Add(use);
        }
        else if (use.Level < uses[index].Level ||
            (use.Level == uses[index].Level && use.QuestId == null))
        {
            uses[index] = use;
        }
    }

    private static IngredientUses GetUses(Dictionary<string, IngredientUses> index, MongoId ingredient)
    {
        var id = ingredient.ToString();
        if (!index.TryGetValue(id, out var uses))
        {
            uses = new IngredientUses();
            index.Add(id, uses);
        }

        return uses;
    }

    private static ItemUse CreateUse(TemplateTable templates, MongoId product, double quantity, string? location, int output)
    {
        return new ItemUse
        {
            Product = product.ToString(),
            Name = templates.Items.GetValueOrDefault(product)?.Name ?? "",
            Quantity = quantity,
            Location = location ?? "",
            Output = output
        };
    }

    private static bool IsMoney(MongoId id)
    {
        return id.ToString() is "5449016a4bdc2d6f028b456f" or "5696686a4bdc2da3298b456a" or "569668774bdc2da2298b4568";
    }
}
