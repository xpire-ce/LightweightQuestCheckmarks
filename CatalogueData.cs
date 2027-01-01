using System.Collections.Generic;

namespace LightweightQuestCheckmarks;

internal sealed class IngredientUses
{
    public List<ItemUse> Barters { get; set; }
    public List<ItemUse> Crafts { get; set; }
}

internal sealed class ItemUse
{
    public string OfferId { get; set; }
    public string Product { get; set; }
    public string Name { get; set; }
    public string Location { get; set; }
    public bool IsResource { get; set; }
    public int Level { get; set; }
    public string QuestId { get; set; }
    public string QuestName { get; set; }
    public bool QuestStarted { get; set; }
    public double Quantity { get; set; }
    public int Output { get; set; }
}

internal sealed class CatalogueQuest
{
    public string Id { get; set; }
    public string Name { get; set; }
    public string ChapterId { get; set; }
    public int Prestige { get; set; }
    public CatalogueObjective[] Objectives { get; set; }
}

internal sealed class CatalogueObjective
{
    public string Id { get; set; }
    public string Type { get; set; }
    public string[] Targets { get; set; }
    public float Quantity { get; set; }
    public string CompareMethod { get; set; }
    public string ParentId { get; set; }
    public bool FoundInRaid { get; set; }
    public int MinDurability { get; set; }
    public int MaxDurability { get; set; }
    public int DogtagLevel { get; set; }
    public bool Encoded { get; set; }
}
