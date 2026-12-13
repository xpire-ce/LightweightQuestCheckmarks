namespace LightweightQuestCheckmarks;

internal sealed class CatalogueQuest
{
    public string Id { get; set; }
    public string Name { get; set; }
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
