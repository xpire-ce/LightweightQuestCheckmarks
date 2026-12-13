using System;
using System.Collections.Generic;
using System.Text;
using EFT;
using EFT.Hideout;

namespace LightweightQuestCheckmarks;

internal sealed class HideoutRequirements
{
    private readonly Dictionary<MongoID, List<Upgrade>> _byTemplate = new();
    private readonly HashSet<ItemRequirement> _trackedRequirements = new();

    public bool Contains(MongoID templateId)
    {
        return _byTemplate.ContainsKey(templateId);
    }

    public bool Tracks(ItemRequirement requirement)
    {
        return _trackedRequirements.Contains(requirement);
    }

    public HideoutRequirements Capture()
    {
        var snapshot = new HideoutRequirements();
        foreach (var entry in _byTemplate)
        {
            // Rebuild replaces each list instead of changing a published list.
            snapshot._byTemplate.Add(entry.Key, entry.Value);
        }

        return snapshot;
    }

    public void Rebuild(HideoutRepresentation hideout, HashSet<MongoID> changed)
    {
        changed?.UnionWith(_byTemplate.Keys);
        _byTemplate.Clear();
        _trackedRequirements.Clear();
        if (hideout == null || hideout.AreaDatas == null)
        {
            return;
        }

        foreach (var area in hideout.AreaDatas)
        {
            var template = area?.Template;
            if (template is null || !template.Enabled || template.Stages == null)
            {
                continue;
            }

            var completedThrough = area.CurrentLevel + (UpgradeInProgress(area.Status) ? 1 : 0);
            foreach (var stage in template.Stages)
            {
                if (stage.Key <= completedThrough || stage.Value?.Requirements == null)
                {
                    continue;
                }

                foreach (var requirement in stage.Value.Requirements)
                {
                    if (requirement is not ItemRequirement { Type: ERequirementType.Item } item ||
                        !ProfileIndex.IsTemplateId(item.TemplateId) || IsCurrency(item.TemplateId))
                    {
                        continue;
                    }

                    _trackedRequirements.Add(item);
                    if (item.IntCount <= 0)
                    {
                        continue;
                    }

                    MongoID id = item.TemplateId;
                    if (!_byTemplate.TryGetValue(id, out var upgrades))
                    {
                        upgrades = new List<Upgrade>();
                        _byTemplate.Add(id, upgrades);
                    }

                    upgrades.Add(new Upgrade(template.Type, stage.Key, item.IntCount, item.IsSpawnedInSession));
                }
            }
        }

        changed?.UnionWith(_byTemplate.Keys);
    }

    public void AppendTooltip(StringBuilder text, MongoID templateId,
        (int Total, int FoundInRaid) counts, (string Start, string End) detail)
    {
        if (!_byTemplate.TryGetValue(templateId, out var upgrades))
        {
            return;
        }

        var total = 0;
        foreach (var upgrade in upgrades)
        {
            total += upgrade.Quantity;
        }

        text.AppendLine().AppendLine().Append("<color=#59DFFF><b>Hideout</b></color>").Append(detail.Start)
            .Append("<b>").AppendQuantity(total).Append("</b> needed").Append(detail.End);

        foreach (var upgrade in upgrades)
        {
            var owned = upgrade.FoundInRaid ? counts.FoundInRaid : counts.Total;
            var usable = Math.Min(owned, upgrade.Quantity);
            text.AppendLine().Append(upgrade.Area.LocalizeAreaName()).Append(" Lv. ").Append(upgrade.Level)
                .Append(detail.Start).Append("<b>").AppendQuantity(usable).Append('/').AppendQuantity(upgrade.Quantity)
                .Append("</b>").Append(detail.End);

            if (upgrade.FoundInRaid)
            {
                text.Append(detail.Start).Append("<color=#FFD56A>FiR required</color>").Append(detail.End);
            }
        }
    }

    public static bool UpgradeInProgress(EAreaStatus status)
    {
        return status is EAreaStatus.Constructing or EAreaStatus.Upgrading or EAreaStatus.AutoUpgrading
            or EAreaStatus.ReadyToInstallConstruct or EAreaStatus.ReadyToInstallUpgrade;
    }

    private static bool IsCurrency(string templateId)
    {
        return templateId is "5449016a4bdc2d6f028b456f" or "5696686a4bdc2da3298b456a" or "569668774bdc2da2298b4568";
    }

    private readonly struct Upgrade
    {
        public Upgrade(EAreaType area, int level, int quantity, bool foundInRaid)
        {
            Area = area;
            Level = level;
            Quantity = quantity;
            FoundInRaid = foundInRaid;
        }

        public EAreaType Area { get; }
        public int Level { get; }
        public int Quantity { get; }
        public bool FoundInRaid { get; }
    }
}
