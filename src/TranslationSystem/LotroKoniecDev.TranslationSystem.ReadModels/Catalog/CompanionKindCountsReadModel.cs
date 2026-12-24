namespace LotroKoniecDev.TranslationSystem.ReadModels.Catalog;

/// <summary>
/// The property names are the keys of the stored JSON, so a rename is a schema change (ADR-0086).
/// </summary>
public sealed record CompanionKindCountsReadModel
{
    public required string Kind { get; init; }
    public int Entries { get; init; }
    public int Slots { get; init; }
    public int MatchedSlots { get; init; }
    public int DanglingSlots { get; init; }
}
