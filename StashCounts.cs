using System;
using System.Collections.Generic;
using EFT;
using EFT.InventoryLogic;

namespace LightweightQuestCheckmarks;

internal sealed class StashCounts
{
    private readonly Dictionary<string, Item> _touched = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ItemQuantity> _items = new(StringComparer.Ordinal);
    private readonly Dictionary<MongoID, (int Total, int FoundInRaid)> _totals = new();
    private readonly Dictionary<MongoID, (int Total, int FoundInRaid)> _loadoutTotals = new();
    private Item _root;
    private Item _equipment;

    public void Touch(Item item)
    {
        if (item != null)
        {
            _touched[item.Id] = item;
        }
    }

    public (int Total, int FoundInRaid) Get(MongoID template)
    {
        return _totals.TryGetValue(template, out var counts) ? counts : default;
    }

    public (int Total, int FoundInRaid) GetLoadout(MongoID template)
    {
        return _loadoutTotals.TryGetValue(template, out var counts) ? counts : default;
    }

    public Dictionary<MongoID, (int Total, int FoundInRaid)> Capture(Item root, Item equipment)
    {
        if (root == null)
        {
            return _root != null ? new(_totals) : null;
        }

        try
        {
            Apply(root, equipment);
            return new Dictionary<MongoID, (int Total, int FoundInRaid)>(_totals);
        }
        catch
        {
            // Root seeding may have stopped partway through.
            _root = null;
            _equipment = null;
            _items.Clear();
            _totals.Clear();
            _loadoutTotals.Clear();
            DiscardPending();
            throw;
        }
    }

    public void DiscardPending()
    {
        _touched.Clear();
    }

    public void Apply(Item root, Item equipment)
    {
        // Raid equipment must stay separate from the menu's owned count.
        equipment = root == null ? null : equipment;

        if (!ReferenceEquals(root, _root) || !ReferenceEquals(equipment, _equipment))
        {
            _root = root;
            _equipment = equipment;
            _items.Clear();
            _totals.Clear();
            _loadoutTotals.Clear();

            if (_root != null)
            {
                Seed(_root, Location.Stash);
                Seed(_equipment, Location.Loadout);
            }
        }
        else if (_root != null)
        {
            foreach (var item in _touched.Values)
            {
                if (ReferenceEquals(item, _root) || ReferenceEquals(item, _equipment))
                {
                    continue;
                }

                var location = FindLocation(item);
                _items.TryGetValue(item.Id, out var previous);
                if (location != previous.Location && item.TryCast<CompoundItem>() != null)
                {
                    foreach (var child in item.GetAllItems())
                    {
                        Update(child, FindLocation(child));
                    }
                }

                Update(item, location);
            }
        }

        _touched.Clear();
    }

    private void Seed(Item root, Location location)
    {
        if (root == null)
        {
            return;
        }

        foreach (var item in root.GetAllItems())
        {
            if (!ReferenceEquals(item, root))
            {
                Update(item, location);
            }
        }
    }

    private Location FindLocation(Item item)
    {
        // Detached items can still be queued when a removal is applied.
        var address = item.CurrentAddress;
        while (address != null && address.TryCast<OwnerItself>() == null)
        {
            var parent = address.Container?.ParentItem;
            if (parent == null)
            {
                break;
            }

            if (ReferenceEquals(parent, _root))
            {
                return Location.Stash;
            }

            if (ReferenceEquals(parent, _equipment))
            {
                return Location.Loadout;
            }

            address = parent.CurrentAddress;
        }

        return Location.Outside;
    }

    private void Update(Item item, Location location)
    {
        var current = new ItemQuantity(location, item.TemplateId, item.StackObjectsCount,
            item.MarkedAsSpawnedInSession ? item.StackObjectsCount : 0);

        if (_items.TryGetValue(item.Id, out var previous))
        {
            if (previous.Equals(current))
            {
                return;
            }

            Add(previous, -1);
            _items.Remove(item.Id);
        }

        if (location != Location.Outside)
        {
            _items[item.Id] = current;
            Add(current, 1);
        }
    }

    private void Add(ItemQuantity quantity, int sign)
    {
        var totals = quantity.Location == Location.Stash ? _totals : _loadoutTotals;
        totals.TryGetValue(quantity.Template, out var counts);

        counts.Total += quantity.Count * sign;
        counts.FoundInRaid += quantity.FoundInRaid * sign;
        if (counts.Total == 0)
        {
            totals.Remove(quantity.Template);
        }
        else
        {
            totals[quantity.Template] = counts;
        }
    }

    private enum Location
    {
        Outside,
        Stash,
        Loadout
    }

    private readonly struct ItemQuantity : IEquatable<ItemQuantity>
    {
        public ItemQuantity(Location location, MongoID template, int count, int foundInRaid)
        {
            Location = location;
            Template = template;
            Count = count;
            FoundInRaid = foundInRaid;
        }

        public Location Location { get; }
        public MongoID Template { get; }
        public int Count { get; }
        public int FoundInRaid { get; }

        public bool Equals(ItemQuantity other)
        {
            return Location == other.Location && Template.Equals(other.Template) &&
                Count == other.Count && FoundInRaid == other.FoundInRaid;
        }
    }
}
