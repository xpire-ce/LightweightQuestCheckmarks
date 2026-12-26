using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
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
                        AddUse(GetUses(index, ingredient.Key).Barters ??= new(), use);
                    }
                }
            }
        }

        foreach (var recipe in hideout.Production?.Recipes ?? [])
        {
            if (recipe.Requirements == null)
            {
                continue;
            }

            var ingredients = recipe.Requirements.Where(entry => entry.Type == "Item" && entry.Count is > 0 &&
                entry.TemplateId.HasValue && !IsMoney(entry.TemplateId.Value)).GroupBy(entry => entry.TemplateId!.Value);
            foreach (var ingredient in ingredients)
            {
                var use = CreateUse(templates, recipe.EndProduct, ingredient.Sum(entry => (double)entry.Count!.Value),
                    ((int)recipe.AreaType).ToString(), recipe.Count ?? 1);
                AddUse(GetUses(index, ingredient.Key).Crafts ??= new(), use);
            }
        }

        return index;
    }

    private static void AddUse(List<ItemUse> uses, ItemUse use)
    {
        if (!uses.Exists(entry => entry.OfferId == use.OfferId && entry.Product == use.Product && entry.Location == use.Location &&
            entry.Quantity == use.Quantity && entry.Output == use.Output))
        {
            uses.Add(use);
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
