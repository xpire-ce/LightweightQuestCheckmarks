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
    private readonly Dictionary<string, string> _chapters = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Requirement>> _byQuest = new();
    private readonly Dictionary<string, QuestStatusData> _dirtyQuests = new();
    private readonly HashSet<MongoID> _changedTemplates = new();
    private readonly Dictionary<MongoID, Badge> _badges = new();
    private readonly HashSet<string> _nativeQuests = new(StringComparer.Ordinal);
    private readonly Dictionary<string, EQuestStatus> _questStatus = new(StringComparer.Ordinal);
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

    public string ProfileId => _profile.Id;

    public QuestController Controller { get; private set; }
    public InventoryController InventoryController { get; private set; }

    private ConditionsConnectorsManager<Quest> _conditions;
    private Action<ProfileIndex> _queueUpdate;
    private readonly HashSet<Quest> _trackedQuests = new();
    private Il2CppSystem.Action _profileUpdated;
    private Il2CppSystem.Action<Quest> _questChanged;
    private Il2CppSystem.Action<Quest, bool> _statusChanged;
    private ConditionsConnectorsManager<Quest>.ConditionValueChangeDelegate _valueChanged;

    public StashCounts Counts { get; } = new();
    public bool CatalogueRequested { get; set; }
    public bool Failed { get; private set; }

    public void StopUpdates()
    {
        Failed = true;
        Disconnect();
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

    public void Connect(QuestController controller, InventoryController inventory, Action<ProfileIndex> queueUpdate)
    {
        Controller = controller;
        InventoryController = inventory;
        _queueUpdate = queueUpdate;
        _questChanged = (Action<Quest>)QuestChanged;
        _statusChanged = (Action<Quest, bool>)((quest, _) => QuestChanged(quest));

        if (inventory != null)
        {
            _profileUpdated = (Action)(() => _queueUpdate?.Invoke(this));
            inventory.add_OnProfileUpdate(_profileUpdated);
        }
    }

    public void WatchConditions()
    {
        if (Controller == null || Failed)
        {
            return;
        }

        var manager = Controller.ConditionsConnectorsManager;
        if (manager == null || manager == _conditions)
        {
            return;
        }

        // Partial progress can change before the quest changes status.
        _conditions?.remove_OnConditionValueChanged(_valueChanged);
        _valueChanged = (Action<Quest, EQuestStatus, Condition, bool>)((quest, _, _, _) => QuestChanged(quest));
        _conditions = manager;
        manager.add_OnConditionValueChanged(_valueChanged);
    }

    public void Disconnect()
    {
        _queueUpdate = null;
        _conditions?.remove_OnConditionValueChanged(_valueChanged);
        InventoryController?.remove_OnProfileUpdate(_profileUpdated);
        foreach (var quest in _trackedQuests)
        {
            quest.remove_OnConditionChanged(_questChanged);
            quest.remove_OnStatusChanged(_statusChanged);
        }

        _trackedQuests.Clear();
        Controller = null;
        _conditions = null;
        InventoryController = null;
        _profileUpdated = null;
        _valueChanged = null;
        _questChanged = null;
        _statusChanged = null;
    }

    public void TrackQuest(Quest quest)
    {
        if (_conditions == null)
        {
            WatchConditions();
        }

        QuestChanged(quest);
        if (!_trackedQuests.Add(quest))
        {
            return;
        }

        quest.add_OnConditionChanged(_questChanged);
        quest.add_OnStatusChanged(_statusChanged);

        if (quest.Template == null)
        {
            return;
        }

        if (quest.TryCast<MainQuest>()?.Chapter?.Template is { } chapter)
        {
            _chapters[quest.Template.Id] = chapter.Id;
        }
        else if (quest.TryCast<QuestChapter>()?.SubQuests is { } children)
        {
            var chapterId = quest.Template.Id;
            foreach (var id in children)
            {
                _chapters[id.ToString()] = chapterId;
            }
        }
    }

    private void QuestChanged(Quest quest)
    {
        if (quest?._statusData is { Id: not null } data)
        {
            _dirtyQuests[data.Id] = data;
            _queueUpdate?.Invoke(this);
        }
    }

    public Dictionary<string, EQuestStatus> CaptureQuests()
    {
        return new Dictionary<string, EQuestStatus>(_questStatus, StringComparer.Ordinal);
    }

    public HashSet<MongoID> ApplyChanges()
    {
        _changedTemplates.Clear();
        var mergeCatalogue = _book != null || _receivedCatalogue != null;
        if (_book != null)
        {
            var storage = ConditionalTemplatesStorage.Instance;
            var known = new Dictionary<string, QuestStatusData>(StringComparer.Ordinal);
            if (_profile.QuestsData != null)
            {
                foreach (var quest in _profile.QuestsData)
                {
                    known[quest.Id] = quest;
                    _questStatus[quest.Id] = quest.Status;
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
                    UpdateQuest(new QuestStatusData { Id = template.Id, Status = EQuestStatus.Locked }, template);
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
                    if (!string.IsNullOrEmpty(entry.ChapterId))
                    {
                        _chapters[entry.Id] = entry.ChapterId;
                        if (_byQuest.TryGetValue(entry.Id, out var existing))
                        {
                            foreach (var requirement in existing)
                            {
                                _changedTemplates.Add(requirement.Template);
                            }
                        }
                    }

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
            _questStatus[quest.Id] = quest.Status;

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
                if (IsMainTask(requirement.Quest))
                {
                    badge.MainFoundInRaid |= category;
                    if (!requirement.FoundInRaid || !requirement.Active)
                    {
                        badge.MainOrdinary |= category;
                    }
                }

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

    private bool IsMainTask(QuestTemplate template)
    {
        return _chapters.ContainsKey(template.Id) || template.IsMainQuest;
    }

    public BadgeCategory GetMainCategories(Item item)
    {
        _badges.TryGetValue(item.TemplateId, out var badge);
        return item.MarkedAsSpawnedInSession ? badge.MainFoundInRaid : badge.MainOrdinary;
    }

    public BadgeCategory GetBadgeCategories(Item item, RaidHome home, bool showHideout)
    {
        var categories = GetQuestCategories(item);
        var hideout = home == null ? _hideoutNeeds : home.Hideout;
        if (showHideout && !Failed && hideout?.Contains(item.TemplateId) == true)
        {
            categories |= BadgeCategory.Hideout;
        }

        return categories;
    }

    public string Describe(Item item, int futureQuestLimit, bool showFutureOverflow, bool showAvailable, string separator,
        RaidHome home, bool showHideout, Func<string, string> questSource = null, QuestTooltipLayout layout = null,
        (string AfterHeading, string BetweenQuests) questSpacing = default,
        (string Active, string Upcoming, string Main) headingColors = default, bool mergeMainTasks = false,
        (List<ItemUse> Barters, List<ItemUse> Crafts) uses = default,
        (int Barters, int Crafts) limits = default, Func<string, string> barterSource = null,
        bool showUnlocks = false)
    {
        var categories = GetBadgeCategories(item, home, showHideout);
        if (futureQuestLimit == 0)
        {
            categories &= ~BadgeCategory.Future;
        }

        if (!showAvailable)
        {
            categories &= ~BadgeCategory.Available;
        }

        if (categories == BadgeCategory.None && uses.Barters?.Count is not > 0 && uses.Crafts?.Count is not > 0)
        {
            return string.Empty;
        }

        var counts = home == null ? Counts.Get(item.TemplateId) : home.Get(item.TemplateId);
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
        if (counts is { } stash)
        {
            text.Append(heading).Append("  <b>")
                .AppendQuantity(stash.Total + loadout.Total).Append("</b>").Append(detail.Start)
                .Append("<b>").AppendQuantity(stash.FoundInRaid + loadout.FoundInRaid).Append("</b> FiR")
                .Append(detail.End);
        }
        else
        {
            text.Append("Home stash unavailable");
        }

        if (_byTemplate.TryGetValue(item.TemplateId, out var requirements))
        {
            if (!mergeMainTasks && GetMainCategories(item) != BadgeCategory.None)
            {
                AppendTasks(true);
            }

            AppendTasks(false);

            void AppendTasks(bool main)
            {
                bool? filter = mergeMainTasks ? null : main;
                var active = main ? "Main tasks · Active" : "Active";
                var upcoming = main ? "Main tasks · Upcoming" : "Upcoming";
                var activeColor = main ? headingColors.Main : headingColors.Active;
                var upcomingColor = main ? headingColors.Main : headingColors.Upcoming;

                if ((categories & BadgeCategory.Active) != 0)
                {
                    AppendQuestGroup(text, requirements, item, detail, EQuestStatus.Started, active,
                        activeColor, questSource, layout, questSpacing, mainTasks: filter);
                }

                var headingWritten = (categories & BadgeCategory.Available) != 0 &&
                    AppendQuestGroup(text, requirements, item, detail, EQuestStatus.AvailableForStart,
                        upcoming, upcomingColor, questSource, layout, questSpacing, mainTasks: filter);

                if ((categories & BadgeCategory.Future) != 0)
                {
                    AppendQuestGroup(text, requirements, item, detail, EQuestStatus.Locked, upcoming,
                        upcomingColor, questSource, layout, questSpacing, futureQuestLimit,
                        showFutureOverflow, headingWritten, filter);
                }
            }
        }

        var hideout = home == null ? _hideoutNeeds : home.Hideout;
        if (showHideout)
        {
            hideout?.AppendTooltip(text, item.TemplateId, counts, detail);
        }

        Func<string, bool, bool> questDone = null;
        if (showUnlocks)
        {
            var statuses = home == null ? _questStatus : home.Quests;
            questDone = (id, startedIsEnough) => statuses != null && statuses.TryGetValue(id, out var status) &&
                (status == EQuestStatus.Success ||
                (startedIsEnough && status is EQuestStatus.Started or EQuestStatus.AvailableForFinish));
        }

        Plugin.AppendUses(text, uses.Barters, false, limits.Barters, detail, layout, barterSource, questDone);
        Plugin.AppendUses(text, uses.Crafts, true, limits.Crafts, detail, questDone: questDone);
        layout?.InsertSources(text, detail);
        return text.ToString();
    }

    private bool AppendQuestGroup(StringBuilder text, List<Requirement> requirements, Item item,
        (string Start, string End) detail, EQuestStatus status, string label, string color,
        Func<string, string> questSource, QuestTooltipLayout layout,
        (string AfterHeading, string BetweenQuests) questSpacing, int limit = int.MaxValue,
        bool showOverflow = false, bool headingWritten = false, bool? mainTasks = null)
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

            if (mainTasks.HasValue && IsMainTask(requirement.Quest) != mainTasks.Value)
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

            if (requirement.MinimumDogtagLevel > 0)
            {
                text.Append(detail.Start).Append("Dogtag Lv. ").Append(requirement.MinimumDogtagLevel)
                    .Append('+').Append(detail.End);
            }

            if (newQuest && questSource != null)
            {
                QuestTooltipLayout.AppendOrQueueSource(text, objectiveStart, questSource(lastQuest), detail, layout);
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
        _serverQuests.TryGetValue(template.Id, out var entry);
        if (_chapters.TryGetValue(template.Id, out var chapterId))
        {
            var chapterKey = chapterId + " name";
            var chapter = chapterKey.Localized(null);
            if (!string.IsNullOrWhiteSpace(chapter) && chapter != chapterKey)
            {
                return chapter;
            }
        }

        var name = template.Name;
        var key = template.Id + " name";
        if (!string.IsNullOrWhiteSpace(name) && name != template.NameLocaleKey && name != key)
        {
            return name;
        }

        if (!string.IsNullOrWhiteSpace(entry.Name) && entry.Name != key && entry.Name != template.NameLocaleKey)
        {
            return entry.Name;
        }

        return IsMainTask(template) ? "Main task" : "Quest";
    }

    private void AddMissingQuests()
    {
        var known = new Dictionary<string, QuestStatusData>(StringComparer.Ordinal);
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
                : new QuestStatusData { Id = pair.Key, Status = EQuestStatus.Locked };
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

            if (data.Type == "CompletableItem" && data.Targets.Length == 1)
            {
                conditions.Add(new ConditionCompletableItem { id = data.Id, target = data.Targets[0] });
                continue;
            }

            ConditionMultipleTargets condition = data.Type switch
            {
                "FindItem" => new ConditionFindItem(),
                "HasItem" => new ConditionHasItem(),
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

    private void UpdateQuest(QuestStatusData quest, QuestTemplate template)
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
        if (!active && template.TryCast<RepeatableQuestTemplate>() != null)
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

        var story = IsMainTask(template);
        List<Requirement> added = null;
        var objectives = new List<ConditionMultipleTargets>();
        foreach (var entry in conditions)
        {
            if (story && entry.TryCast<ConditionCompletableItem>() is { } completion)
            {
                if (IsTemplateId(completion.target) && Remaining(quest, completion, 1) > 0)
                {
                    AddRequirement(new Requirement((MongoID)completion.target, template, quest.Status));
                }

                continue;
            }

            // Resolve the native subtype before matching or pairing objectives.
            ConditionMultipleTargets objective = entry.TryCast<ConditionHandoverItem>();
            if (story)
            {
                objective ??= entry.TryCast<ConditionHasItem>();
            }

            objective ??= entry.TryCast<ConditionFindItem>();
            objective ??= entry.TryCast<ConditionLeaveItemAtLocation>();
            if (objective?.target != null)
            {
                objectives.Add(objective);
            }
        }

        var findsByHandover = PairFindAndHandover(objectives);
        foreach (var item in objectives)
        {
            if (item is ConditionFindItem find &&
                (find.TargetIsCategory || findsByHandover?.ContainsValue(find) == true))
            {
                continue;
            }

            var remaining = Remaining(quest, item);
            if (remaining <= 0)
            {
                continue;
            }

            var findRemaining = item is ConditionHandoverItem handover &&
                findsByHandover?.TryGetValue(handover, out var pairedFind) == true
                ? Math.Min(remaining, Remaining(quest, pairedFind))
                : 0;

            // Reading item.target as a managed array copies it, so only do that once.
            string[] targets = item.target;
            for (var targetIndex = 0; targetIndex < targets.Length; targetIndex++)
            {
                var target = targets[targetIndex];
                if (!IsTemplateId(target) || Array.IndexOf(targets, target, 0, targetIndex) >= 0)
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

                AddRequirement(requirement);
            }
        }

        if (added != null)
        {
            _byQuest[quest.Id] = added;
        }

        void AddRequirement(Requirement requirement)
        {
            if (!_byTemplate.TryGetValue(requirement.Template, out var list))
            {
                list = new List<Requirement>();
                _byTemplate.Add(requirement.Template, list);
            }

            list.Add(requirement);
            (added ??= new List<Requirement>()).Add(requirement);
            _changedTemplates.Add(requirement.Template);
        }
    }

    private float Remaining(QuestStatusData quest, Condition condition, float? count = null)
    {
        var quantity = count ?? condition.value;
        if (quest.Status != EQuestStatus.Started)
        {
            return Math.Max(0, quantity);
        }

        if (quest.CompletedConditions?.Contains(condition.id) == true)
        {
            return 0;
        }

        return _profile.TaskConditionCounters?.TryGetValue(condition.id, out var counter) == true
            ? Math.Max(0, quantity - counter.Value)
            : Math.Max(0, quantity);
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
                if (candidate is not ConditionFindItem find || find is ConditionHasItem ||
                    find.TargetIsCategory || find.target == null ||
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
            handover.onlyFoundInRaid != find.onlyFoundInRaid ||
            handover.minDurability != find.minDurability || handover.maxDurability != find.maxDurability ||
            handover.dogtagLevel != find.dogtagLevel || handover.isEncoded != find.isEncoded ||
            handover.target.Length != find.target.Length)
        {
            return false;
        }

        // Story tasks can nest the find step directly under its matching handover.
        var parent = find.ParentId;
        var handoverParent = handover.ParentId;
        var sameParent = parent.HasValue == handoverParent.HasValue &&
            (!parent.HasValue || parent.Value == handoverParent.Value);
        if (!sameParent && (!parent.HasValue || parent.Value != handover.id))
        {
            return false;
        }

        string[] handoverTargets = handover.target;
        string[] findTargets = find.target;
        for (var i = 0; i < findTargets.Length; i++)
        {
            if (Array.IndexOf(handoverTargets, findTargets[i]) < 0 ||
                Array.IndexOf(findTargets, handoverTargets[i]) < 0)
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
        Available = 8,
        Uses = 16,
        Main = 32
    }

    private struct Badge
    {
        public BadgeCategory MainFoundInRaid;
        public BadgeCategory MainOrdinary;
        public BadgeCategory ForFoundInRaid;
        public BadgeCategory ForOrdinaryItem;
    }

    private sealed class Requirement
    {
        public Requirement(MongoID template, QuestTemplate quest, EQuestStatus status)
        {
            Template = template;
            Quest = quest;
            Status = status;
            Remaining = 1;
            Action = "Use";
        }

        public Requirement(MongoID template, QuestTemplate quest, ConditionMultipleTargets condition,
            EQuestStatus status, float remaining, float findRemaining)
        {
            Template = template;
            Quest = quest;
            Status = status;
            Remaining = Math.Max(remaining, findRemaining);
            FindRemaining = findRemaining;
            HandoverRemaining = condition is ConditionHandoverItem ? remaining : 0;
            Alternative = condition.target.Length > 1;
            IsPlacement = condition is ConditionLeaveItemAtLocation;

            if (condition is ConditionItem item)
            {
                FoundInRaid = item.onlyFoundInRaid;
                MinimumDogtagLevel = item.dogtagLevel;
            }

            Action = condition switch
            {
                ConditionHasItem => "Have",
                ConditionFindItem => "Find",
                ConditionHandoverItem when findRemaining > 0 => "Find + hand over",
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
        public int MinimumDogtagLevel { get; }
        public bool Alternative { get; }
    }
}
