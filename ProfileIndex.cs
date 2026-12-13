using System;
using System.Collections.Generic;
using System.Text;
using EFT;
using EFT.Hideout;
using EFT.InventoryLogic;
using EFT.Quests;

namespace LightweightQuestCheckmarks;

internal sealed class ProfileIndex
{
    private readonly Profile _profile;
    private readonly Dictionary<MongoID, List<Requirement>> _byTemplate = new();
    private readonly Dictionary<string, List<Requirement>> _byQuest = new();
    private readonly Dictionary<string, QuestDataClass> _dirtyQuests = new();
    private readonly HashSet<MongoID> _changedTemplates = new();
    private readonly Dictionary<MongoID, Badge> _badges = new();
    private readonly HashSet<string> _nativeQuests = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (QuestTemplate Template, string Name, int Prestige)> _serverQuests =
        new(StringComparer.Ordinal);
    private static readonly string[] PrestigeNumerals = { "I", "II", "III", "IV", "V", "VI", "VII", "VIII", "IX", "X" };
    private CatalogueQuest[] _receivedCatalogue;
    private QuestBook _book;
    private HideoutRequirements _hideoutNeeds;
    private HideoutRepresentation _hideout;
    private bool _hideoutDirty;

    public ProfileIndex(Profile profile)
    {
        _profile = profile;
    }

    public StashCounts Counts { get; } = new();
    public bool CatalogueRequested { get; set; }
    public bool Failed { get; private set; }

    public void StopUpdates()
    {
        Failed = true;
        _book = null;
        _receivedCatalogue = null;
        _hideout = null;
        _hideoutNeeds = null;
        _dirtyQuests.Clear();
        Counts.DiscardPending();
    }

    public void UseBook(QuestBook book)
    {
        _book = book;
    }

    public void UseServerCatalogue(CatalogueQuest[] quests)
    {
        _receivedCatalogue = quests;
    }

    public void UseHideout(HideoutRepresentation hideout)
    {
        _hideout = hideout;
        _hideoutDirty = true;
    }

    public bool TracksHideoutRequirement(ItemRequirement requirement)
    {
        return _hideoutNeeds?.Tracks(requirement) == true;
    }

    public HideoutRequirements CaptureHideout()
    {
        if (!_hideoutDirty)
        {
            return _hideoutNeeds?.Capture();
        }

        if (_hideout == null)
        {
            return null;
        }

        var snapshot = new HideoutRequirements();
        snapshot.Rebuild(_hideout, null);
        return snapshot;
    }

    public Dictionary<MongoID, (int Total, int FoundInRaid)> CaptureStash()
    {
        return Counts.Capture(_profile.Inventory.Stash, _profile.Inventory.Equipment);
    }

    public void QuestChanged(Quest quest)
    {
        if (quest.questDataClass is { } data)
        {
            _dirtyQuests[data.Id] = data;
        }
    }

    public HashSet<MongoID> ApplyChanges()
    {
        _changedTemplates.Clear();
        var mergeCatalogue = _book != null || _receivedCatalogue != null;
        if (_book != null)
        {
            var storage = ConditionalTemplatesStorage.Instance;
            var known = new Dictionary<string, QuestDataClass>(StringComparer.Ordinal);
            if (_profile.QuestsData != null)
            {
                foreach (var quest in _profile.QuestsData)
                {
                    known[quest.Id] = quest;
                }
            }

            _changedTemplates.UnionWith(_byTemplate.Keys);
            _byTemplate.Clear();
            _byQuest.Clear();
            _nativeQuests.Clear();
            foreach (var template in storage.GetAllProfileQuestTemplates(_profile.Id))
            {
                _nativeQuests.Add(template.Id);
                if (known.TryGetValue(template.Id, out var quest))
                {
                    UpdateQuest(quest, template);
                    known.Remove(template.Id);
                }
                else if (_book.CanProgress(template) || _book.CanAcceptanceOrFinishing(template))
                {
                    UpdateQuest(new QuestDataClass { Id = template.Id, Status = EQuestStatus.Locked }, template);
                }
            }

            foreach (var quest in known.Values)
            {
                if (quest.Template != null)
                {
                    _nativeQuests.Add(quest.Id);
                    UpdateQuest(quest, quest.Template);
                }
            }

            _book = null;
        }

        if (_receivedCatalogue != null)
        {
            foreach (var entry in _receivedCatalogue)
            {
                if (entry?.Id != null && CreateTemplate(entry) is { } template)
                {
                    _serverQuests[entry.Id] = (template, entry.Name, entry.Prestige);
                }
            }

            _receivedCatalogue = null;
        }

        if (mergeCatalogue && _serverQuests.Count != 0)
        {
            AddMissingQuests();
        }

        foreach (var quest in _dirtyQuests.Values)
        {
            if (quest.Template != null)
            {
                _nativeQuests.Add(quest.Id);
                UpdateQuest(quest, quest.Template);
            }
            else if (_serverQuests.TryGetValue(quest.Id, out var entry))
            {
                UpdateQuest(quest, entry.Template);
            }
        }

        _dirtyQuests.Clear();
        foreach (var template in _changedTemplates)
        {
            if (!_byTemplate.TryGetValue(template, out var requirements))
            {
                _badges.Remove(template);
                continue;
            }

            Badge badge = default;
            foreach (var requirement in requirements)
            {
                var category = requirement.Status switch
                {
                    EQuestStatus.Started => BadgeCategory.Active,
                    EQuestStatus.AvailableForStart => BadgeCategory.Available,
                    _ => BadgeCategory.Future
                };
                badge.ForFoundInRaid |= category;
                if (!requirement.FoundInRaid || !requirement.Active)
                {
                    badge.ForOrdinaryItem |= category;
                }
            }

            _badges[template] = badge;
        }

        if (_hideoutDirty)
        {
            _hideoutNeeds ??= new HideoutRequirements();
            _hideoutNeeds.Rebuild(_hideout, _changedTemplates);
            if (_hideout == null)
            {
                _hideoutNeeds = null;
            }

            _hideoutDirty = false;
        }

        var inventory = _profile.Inventory;
        Counts.Apply(inventory?.Stash, inventory?.Equipment);
        return _changedTemplates;
    }

    public BadgeCategory GetQuestCategories(Item item)
    {
        if (Failed)
        {
            return BadgeCategory.None;
        }

        _badges.TryGetValue(item.TemplateId, out var badge);
        return item.MarkedAsSpawnedInSession ? badge.ForFoundInRaid : badge.ForOrdinaryItem;
    }

    public BadgeCategory GetBadgeCategories(Item item, RaidHome home)
    {
        var categories = GetQuestCategories(item);
        var hideout = home == null ? _hideoutNeeds : home.Hideout;
        if (!Failed && hideout?.Contains(item.TemplateId) == true)
        {
            categories |= BadgeCategory.Hideout;
        }

        return categories;
    }

    public string Describe(Item item, int futureQuestLimit, bool showFutureOverflow, bool showAvailable, string separator,
        RaidHome home, Func<string, string> questSource = null, QuestTooltipLayout layout = null,
        (string AfterHeading, string BetweenQuests) questSpacing = default)
    {
        var categories = GetBadgeCategories(item, home);
        if (futureQuestLimit == 0)
        {
            categories &= ~BadgeCategory.Future;
        }

        if (!showAvailable)
        {
            categories &= ~BadgeCategory.Available;
        }

        if (categories == BadgeCategory.None)
        {
            return string.Empty;
        }

        var counts = home?.Get(item.TemplateId) ?? Counts.Get(item.TemplateId);
        var loadout = home == null ? Counts.GetLoadout(item.TemplateId) : default;
        var heading = home != null ? "Home stash" : loadout.Total > 0 ? "Owned" : "In stash";
        (string Start, string End) detail = separator switch
        {
            "Larger dot" => (" • ", ""),
            "Vertical line" => (" | ", ""),
            "Parentheses" => (" (", ")"),
            "Line break" => ("\n  ", ""),
            _ => (" · ", "")
        };

        var text = new StringBuilder();
        text.Append(heading).Append("  <b>")
            .AppendQuantity(counts.Total + loadout.Total).Append("</b>").Append(detail.Start)
            .Append("<b>").AppendQuantity(counts.FoundInRaid + loadout.FoundInRaid).Append("</b> FiR")
            .Append(detail.End);

        if (_byTemplate.TryGetValue(item.TemplateId, out var requirements))
        {
            if ((categories & BadgeCategory.Active) != 0)
            {
                AppendQuestGroup(text, requirements, item, detail, EQuestStatus.Started, "Active", "#67FF20",
                    questSource, layout, questSpacing);
            }

            var upcomingHeading = (categories & BadgeCategory.Available) != 0 &&
                AppendQuestGroup(text, requirements, item, detail, EQuestStatus.AvailableForStart, "Upcoming", "#FF72E3",
                    questSource, layout, questSpacing);

            if ((categories & BadgeCategory.Future) != 0)
            {
                AppendQuestGroup(text, requirements, item, detail, EQuestStatus.Locked, "Upcoming", "#FF72E3",
                    questSource, layout, questSpacing, futureQuestLimit, showFutureOverflow, upcomingHeading);
            }
        }

        layout?.InsertSources(text, detail);
        var hideout = home == null ? _hideoutNeeds : home.Hideout;
        hideout?.AppendTooltip(text, item.TemplateId, counts, detail);
        return text.ToString();
    }

    private bool AppendQuestGroup(StringBuilder text, List<Requirement> requirements, Item item,
        (string Start, string End) detail, EQuestStatus status, string label, string color,
        Func<string, string> questSource, QuestTooltipLayout layout,
        (string AfterHeading, string BetweenQuests) questSpacing, int limit = int.MaxValue,
        bool showOverflow = false, bool headingWritten = false)
    {
        var questCount = 0;
        string lastQuest = null;
        foreach (var requirement in requirements)
        {
            var group = requirement.Status == EQuestStatus.AvailableAfter ? EQuestStatus.Locked : requirement.Status;
            if (group != status || (requirement.Active && requirement.FoundInRaid && !item.MarkedAsSpawnedInSession))
            {
                continue;
            }

            var newQuest = lastQuest != requirement.Quest.Id;
            if (newQuest)
            {
                lastQuest = requirement.Quest.Id;
                questCount++;
            }

            if (questCount > limit)
            {
                if (!showOverflow)
                {
                    break;
                }

                continue;
            }

            if (newQuest)
            {
                var startsSection = !headingWritten;
                if (startsSection)
                {
                    text.AppendLine().AppendLine().Append("<color=").Append(color)
                        .Append("><b>").Append(label).Append("</b></color>");
                    headingWritten = true;
                }

                text.AppendLine().Append(startsSection ? questSpacing.AfterHeading : questSpacing.BetweenQuests);
                var title = QuestName(requirement.Quest);
                var prestige = "";
                if (_serverQuests.TryGetValue(requirement.Quest.Id, out var entry) && entry.Prestige > 0)
                {
                    var tier = entry.Prestige <= PrestigeNumerals.Length
                        ? PrestigeNumerals[entry.Prestige - 1]
                        : entry.Prestige.ToString();
                    prestige = detail.Start + "<color=#72C8FF>Prestige " + tier + "</color>" + detail.End;
                }

                if (layout == null)
                {
                    text.Append("<color=#FFFFFF><b>").Append(title).Append("</b></color>").Append(prestige);
                }
                else
                {
                    layout.AppendTitle(text, title, prestige);
                }
            }

            text.AppendLine();
            var objectiveStart = text.Length;
            text.Append("  ");

            if (requirement.FindRemaining > 0 && requirement.HandoverRemaining > 0 &&
                requirement.FindRemaining != requirement.HandoverRemaining)
            {
                text.Append("Find ").AppendQuantity(requirement.FindRemaining)
                    .Append(detail.Start).Append("Hand over ").AppendQuantity(requirement.HandoverRemaining)
                    .Append(detail.End);
            }
            else
            {
                text.Append(requirement.Action).Append(" <b>").AppendQuantity(requirement.Remaining)
                    .Append("</b>");
            }

            if (requirement.Alternative)
            {
                text.Append("<sup>*</sup>");
            }

            if (requirement.FoundInRaid)
            {
                text.Append(detail.Start).Append("<color=#FFD56A>FiR</color>").Append(detail.End);
            }

            if (newQuest)
            {
                var source = questSource?.Invoke(lastQuest);
                if (!string.IsNullOrWhiteSpace(source))
                {
                    source = source.Trim().Replace('<', '‹').Replace('>', '›').Replace('\r', ' ').Replace('\n', ' ');
                    if (layout != null)
                    {
                        layout.QueueSource(objectiveStart, text.Length, source);
                    }
                    else
                    {
                        text.Append(detail.Start).Append("<color=#71DFC0>").Append(source)
                            .Append("</color>").Append(detail.End);
                    }
                }
            }
        }

        if (showOverflow && questCount > limit)
        {
            var hidden = questCount - limit;
            text.AppendLine().AppendLine().Append("<color=#A9B8D0>+").AppendQuantity(hidden)
                .Append(hidden == 1 ? " more future quest</color>" : " more future quests</color>");
        }

        return headingWritten;
    }

    private string QuestName(QuestTemplate template)
    {
        var name = template.Name;
        return (string.IsNullOrEmpty(name) || name == template.NameLocaleKey) &&
            _serverQuests.TryGetValue(template.Id, out var entry) && !string.IsNullOrEmpty(entry.Name)
                ? entry.Name
                : name;
    }

    private void AddMissingQuests()
    {
        var known = new Dictionary<string, QuestDataClass>(StringComparer.Ordinal);
        if (_profile.QuestsData != null)
        {
            foreach (var quest in _profile.QuestsData)
            {
                known[quest.Id] = quest;
            }
        }

        foreach (var pair in _serverQuests)
        {
            if (_nativeQuests.Contains(pair.Key))
            {
                continue;
            }

            var quest = known.TryGetValue(pair.Key, out var data)
                ? data
                : new QuestDataClass { Id = pair.Key, Status = EQuestStatus.Locked };
            UpdateQuest(quest, pair.Value.Template);
        }
    }

    private static QuestTemplate CreateTemplate(CatalogueQuest quest)
    {
        if (quest.Objectives == null)
        {
            return null;
        }

        var conditions = new ConditionCollection();
        foreach (var data in quest.Objectives)
        {
            if (data?.Targets == null || !IsTemplateId(data.Id) || data.Quantity <= 0)
            {
                continue;
            }

            ConditionMultipleTargets condition = data.Type switch
            {
                "FindItem" => new ConditionFindItem(),
                "HandoverItem" => new ConditionHandoverItem(),
                "LeaveItemAtLocation" => new ConditionLeaveItemAtLocation(),
                _ => null
            };
            if (condition == null)
            {
                continue;
            }

            condition.id = data.Id;
            condition.target = data.Targets;
            condition.value = data.Quantity;
            if (IsTemplateId(data.ParentId))
            {
                condition.ParentId = (MongoID)data.ParentId;
            }

            if (Enum.TryParse<ECompareMethod>(data.CompareMethod, true, out var comparison))
            {
                condition.compareMethod = comparison;
            }

            if (condition is ConditionItem item)
            {
                item.onlyFoundInRaid = data.FoundInRaid;
                item.minDurability = data.MinDurability;
                item.maxDurability = data.MaxDurability;
                item.dogtagLevel = data.DogtagLevel;
                item.isEncoded = data.Encoded;
            }

            conditions.Add(condition);
        }

        return new QuestTemplate
        {
            Id = quest.Id,
            Conditions = new ConditionsDict { [EQuestStatus.AvailableForFinish] = conditions }
        };
    }

    private void UpdateQuest(QuestDataClass quest, QuestTemplate template)
    {
        if (_byQuest.TryGetValue(quest.Id, out var old))
        {
            foreach (var requirement in old)
            {
                var list = _byTemplate[requirement.Template];
                list.Remove(requirement);
                if (list.Count == 0)
                {
                    _byTemplate.Remove(requirement.Template);
                }

                _changedTemplates.Add(requirement.Template);
            }

            _byQuest.Remove(quest.Id);
        }

        var active = quest.Status == EQuestStatus.Started;
        if (!active && template is RepeatableQuestTemplate)
        {
            return;
        }

        if (!active && quest.Status != EQuestStatus.AvailableForStart &&
            quest.Status != EQuestStatus.Locked && quest.Status != EQuestStatus.AvailableAfter)
        {
            return;
        }

        if (template?.Conditions == null ||
            !template.Conditions.TryGetValue(EQuestStatus.AvailableForFinish, out var conditions))
        {
            return;
        }

        var findsByHandover = PairFindAndHandover(conditions);
        List<Requirement> added = null;
        foreach (var condition in conditions)
        {
            if (condition is not ConditionMultipleTargets item || item.target == null ||
                (item is not ConditionFindItem && item is not ConditionHandoverItem &&
                    item is not ConditionLeaveItemAtLocation) ||
                (item is ConditionFindItem find && (find.TargetIsCategory ||
                    findsByHandover?.ContainsValue(find) == true)))
            {
                continue;
            }

            var remaining = Remaining(quest, item);
            var findRemaining = item is ConditionHandoverItem handover &&
                findsByHandover?.TryGetValue(handover, out var pairedFind) == true
                ? Remaining(quest, pairedFind)
                : 0;

            if (remaining <= 0 && findRemaining <= 0)
            {
                continue;
            }

            for (var targetIndex = 0; targetIndex < item.target.Length; targetIndex++)
            {
                var target = item.target[targetIndex];
                if (!IsTemplateId(target) || Array.IndexOf(item.target, target, 0, targetIndex) >= 0)
                {
                    continue;
                }

                MongoID id = target;
                var requirement = new Requirement(id, template, item, quest.Status, remaining, findRemaining);
                if (requirement.IsPlacement && !requirement.Alternative && added != null)
                {
                    var placement = added.Find(existing => existing.IsPlacement && !existing.Alternative &&
                        existing.Template.Equals(id));
                    if (placement != null)
                    {
                        placement.Remaining += remaining;
                        continue;
                    }
                }

                if (!_byTemplate.TryGetValue(id, out var list))
                {
                    list = new List<Requirement>();
                    _byTemplate.Add(id, list);
                }

                list.Add(requirement);
                (added ??= new List<Requirement>()).Add(requirement);
                _changedTemplates.Add(id);
            }
        }

        if (added != null)
        {
            _byQuest[quest.Id] = added;
        }
    }

    private float Remaining(QuestDataClass quest, Condition condition)
    {
        if (quest.Status != EQuestStatus.Started)
        {
            return Math.Max(0, condition.value);
        }

        if (quest.CompletedConditions?.Contains(condition.id) == true)
        {
            return 0;
        }

        return _profile.TaskConditionCounters?.TryGetValue(condition.id, out var counter) == true
            ? Math.Max(0, condition.value - counter.Value)
            : Math.Max(0, condition.value);
    }

    private static Dictionary<ConditionHandoverItem, ConditionFindItem> PairFindAndHandover(
        IEnumerable<Condition> conditions)
    {
        Dictionary<ConditionHandoverItem, ConditionFindItem> pairs = null;
        foreach (var condition in conditions)
        {
            if (condition is not ConditionHandoverItem handover || handover.target == null)
            {
                continue;
            }

            ConditionFindItem match = null;
            foreach (var candidate in conditions)
            {
                if (candidate is not ConditionFindItem find || find.TargetIsCategory || find.target == null ||
                    !SameRequirement(handover, find))
                {
                    continue;
                }

                if (match != null)
                {
                    match = null;
                    break;
                }

                match = find;
            }

            if (match != null)
            {
                (pairs ??= new Dictionary<ConditionHandoverItem, ConditionFindItem>()).Add(handover, match);
            }
        }

        if (pairs == null || pairs.Count < 2)
        {
            return pairs;
        }

        // Repeated handovers can be independent objectives. Preserve those rows if a pairing is ambiguous.
        var unique = new HashSet<ConditionFindItem>();
        var ambiguous = new HashSet<ConditionFindItem>();
        foreach (var find in pairs.Values)
        {
            if (!unique.Add(find))
            {
                ambiguous.Add(find);
            }
        }

        if (ambiguous.Count > 0)
        {
            var candidates = new List<ConditionHandoverItem>(pairs.Keys);
            foreach (var handover in candidates)
            {
                if (ambiguous.Contains(pairs[handover]))
                {
                    pairs.Remove(handover);
                }
            }
        }

        return pairs;
    }

    private static bool SameRequirement(ConditionHandoverItem handover, ConditionFindItem find)
    {
        if (handover.value != find.value || handover.compareMethod != find.compareMethod ||
            handover.ParentId != find.ParentId || handover.onlyFoundInRaid != find.onlyFoundInRaid ||
            handover.minDurability != find.minDurability || handover.maxDurability != find.maxDurability ||
            handover.dogtagLevel != find.dogtagLevel || handover.isEncoded != find.isEncoded ||
            handover.target.Length != find.target.Length)
        {
            return false;
        }

        for (var i = 0; i < find.target.Length; i++)
        {
            if (Array.IndexOf(handover.target, find.target[i]) < 0 ||
                Array.IndexOf(find.target, handover.target[i]) < 0)
            {
                return false;
            }
        }

        return true;
    }

    internal static bool IsTemplateId(string value)
    {
        if (value?.Length != 24)
        {
            return false;
        }

        foreach (var character in value)
        {
            if (!Uri.IsHexDigit(character))
            {
                return false;
            }
        }

        return true;
    }

    [Flags]
    internal enum BadgeCategory
    {
        None,
        Hideout = 1,
        Future = 2,
        Active = 4,
        Available = 8
    }

    private struct Badge
    {
        public BadgeCategory ForFoundInRaid;
        public BadgeCategory ForOrdinaryItem;
    }

    private sealed class Requirement
    {
        public Requirement(MongoID template, QuestTemplate quest, ConditionMultipleTargets condition,
            EQuestStatus status, float remaining, float findRemaining)
        {
            Template = template;
            Quest = quest;
            Status = status;
            Remaining = Math.Max(remaining, findRemaining);
            FindRemaining = findRemaining;
            HandoverRemaining = condition is ConditionHandoverItem ? remaining : 0;
            FoundInRaid = condition is ConditionItem item && item.onlyFoundInRaid;
            Alternative = condition.target.Length > 1;
            IsPlacement = condition is ConditionLeaveItemAtLocation;
            Action = condition switch
            {
                ConditionFindItem => "Find",
                ConditionHandoverItem when findRemaining > 0 && remaining > 0 => "Find + hand over",
                ConditionHandoverItem when findRemaining > 0 => "Find",
                ConditionHandoverItem => "Hand over",
                _ => "Place"
            };
        }

        public MongoID Template { get; }
        public QuestTemplate Quest { get; }
        public float Remaining { get; set; }
        public bool IsPlacement { get; }
        public EQuestStatus Status { get; }
        public bool Active => Status == EQuestStatus.Started;
        public float FindRemaining { get; }
        public float HandoverRemaining { get; }
        public string Action { get; }
        public bool FoundInRaid { get; }
        public bool Alternative { get; }
    }
}
