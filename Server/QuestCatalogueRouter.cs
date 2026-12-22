using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Helpers.Quest;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Mod;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Utils;

namespace LightweightQuestCheckmarks;

public record ModMetadata : IModMetadata
{
    public string ModGuid { get; init; } = "com.xpire.lightweightquestcheckmarks";
    public string Name { get; init; } = "Lightweight Quest Checkmarks";
    public string Author { get; init; } = "Sebastian";
    public List<string>? Contributors { get; init; }
    public SemanticVersioning.Version Version { get; init; } = new("2.0.0");
    public SemanticVersioning.Range SptVersion { get; init; } = new("~5.0.0");
    public bool HasPrepatcher { get; init; }
    public List<string>? Incompatibilities { get; init; }
    public Dictionary<string, SemanticVersioning.Range>? ModDependencies { get; init; }
    public string? Url { get; init; }
    public string License { get; init; } = "MPL-2.0";
}

[Injectable]
public sealed class QuestCatalogueRouter(JsonUtil json, QuestHelper quests,
    QuestAvailabilityHelper availability, ProfileHelper profiles, TemplateTable templates)
    : StaticRouter(json,
    [
        new RouteAction("/lightweight-quest-checkmarks/catalogue",
            (url, request, sessionId, output, token) =>
                new ValueTask<object>(json.Serialize(BuildCatalogue(quests, availability, profiles, templates, sessionId))!))
    ])
{
    private static List<CatalogueQuest> BuildCatalogue(QuestHelper quests, QuestAvailabilityHelper availability,
        ProfileHelper profiles, TemplateTable templates, MongoId sessionId)
    {
        var profile = profiles.GetPmcProfile(sessionId);
        var catalogue = new List<CatalogueQuest>();
        if (profile?.Info == null)
        {
            return catalogue;
        }

        var chapters = GetStoryChapters(templates);
        var prestigeQuests = GetPrestigeQuests(templates.Prestige);
        foreach (var quest in quests.GetQuestsFromDb())
        {
            if (quest.Conditions?.AvailableForFinish == null ||
                availability.QuestIsForOtherSide(profile.Info.Side, quest.Id) ||
                availability.QuestIsProfileBlacklisted(profile.Info.GameVersion, quest.Id) ||
                !availability.QuestIsProfileWhitelisted(profile.Info.GameVersion, quest.Id) ||
                !availability.ShowEventQuestToPlayer(quest.Id))
            {
                continue;
            }

            var objectives = quest.Conditions.AvailableForFinish
                .Select(condition => ToObjective(condition, quest.IsStoryQuest == true)).OfType<CatalogueObjective>().ToArray();
            if (objectives.Length > 0)
            {
                var id = quest.Id.ToString();
                catalogue.Add(new CatalogueQuest
                {
                    Id = id,
                    Name = quest.Name,
                    ChapterId = quest.IsStoryQuest == true ? chapters.GetValueOrDefault(id) : null,
                    Prestige = prestigeQuests.GetValueOrDefault(id),
                    Objectives = objectives
                });
            }
        }

        return catalogue;
    }

    private static Dictionary<string, string> GetStoryChapters(TemplateTable templates)
    {
        var chapters = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var chapter in templates.MainQuests?.Chapters ?? [])
        {
            if (!templates.Quests.TryGetValue(chapter.ChapterId, out var quest))
            {
                continue;
            }

            // Chapters list their individual tasks as quest completion conditions.
            var chapterId = chapter.ChapterId.ToString();
            foreach (var condition in quest.Conditions?.AvailableForFinish ?? [])
            {
                if (condition.ConditionType != "Quest" || condition.Target is not { IsItem: true } target ||
                    string.IsNullOrEmpty(target.Item))
                {
                    continue;
                }

                if (!chapters.TryAdd(target.Item, chapterId) && chapters[target.Item] != chapterId)
                {
                    chapters[target.Item] = null;
                }
            }
        }

        return chapters;
    }

    private static Dictionary<string, int> GetPrestigeQuests(Prestige? prestige)
    {
        var quests = new Dictionary<string, int>(StringComparer.Ordinal);
        if (prestige?.Elements == null)
        {
            return quests;
        }

        for (var i = 0; i < prestige.Elements.Count; i++)
        {
            foreach (var condition in prestige.Elements[i].Conditions ?? [])
            {
                if (condition.ConditionType == "Quest" && condition.Target is { IsItem: true } target &&
                    !string.IsNullOrEmpty(target.Item))
                {
                    var tier = i + 1;
                    if (!quests.TryAdd(target.Item, tier) && quests[target.Item] != tier)
                    {
                        quests[target.Item] = 0;
                    }
                }
            }
        }

        return quests;
    }

    private static CatalogueObjective? ToObjective(QuestCondition condition, bool story)
    {
        var completion = story && condition.ConditionType == "CompletableItem" && condition.IsCompleted == true;
        var supported = condition.ConditionType is "FindItem" or "HandoverItem" or "LeaveItemAtLocation" ||
            (story && condition.ConditionType == "HasItem");
        if (condition.Target == null || (!completion && (!supported || condition.Value is not > 0)))
        {
            return null;
        }

        var targets = condition.Target.IsList ? condition.Target.List.ToArray() : [condition.Target.Item];
        if (targets.Length == 0 || targets.All(string.IsNullOrEmpty))
        {
            return null;
        }

        return new CatalogueObjective
        {
            Id = condition.Id.ToString(),
            Type = condition.ConditionType,
            Targets = targets,
            Quantity = completion ? 1 : (float)condition.Value.Value,
            CompareMethod = condition.CompareMethod,
            ParentId = condition.ParentId,
            FoundInRaid = condition.OnlyFoundInRaid ?? false,
            MinDurability = (int)(condition.MinDurability ?? 0),
            MaxDurability = (int)(condition.MaxDurability ?? 100),
            DogtagLevel = condition.DogtagLevel ?? 0,
            Encoded = condition.IsEncoded ?? false
        };
    }
}
