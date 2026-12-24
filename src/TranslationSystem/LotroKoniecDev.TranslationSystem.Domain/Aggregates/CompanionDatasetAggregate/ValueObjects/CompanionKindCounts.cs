using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Guards;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.CompanionDatasetAggregate.ValueObjects;

/// <summary>
/// What one import brought for one kind. The property names are the keys of the stored JSON, so a
/// rename is a schema change (ADR-0086).
/// </summary>
public sealed class CompanionKindCounts : ValueObject
{
    public CatalogKind Kind { get; private init; }
    public int Entries { get; private init; }
    public int Slots { get; private init; }

    /// <summary>
    /// Slots that matched a live translation row at the time of the import.
    /// </summary>
    public int MatchedSlots { get; private init; }

    /// <summary>
    /// Slots with no live row: it is missing, or an import marked it as removed. Some are normal, because
    /// their files and our export can come from different game versions (spec 0008).
    /// </summary>
    public int DanglingSlots { get; private init; }

    /// <remarks>
    /// An import holds a kind only with entries, and an entry has at least one text (ADR-0086 §5).
    /// </remarks>
    public static CompanionKindCounts Create(CatalogKind kind, int entries, int slots, int matchedSlots)
    {
        Ensure.IsValidNonDefaultEnum(kind);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(entries);
        ArgumentOutOfRangeException.ThrowIfLessThan(slots, entries);
        ArgumentOutOfRangeException.ThrowIfNegative(matchedSlots);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(matchedSlots, slots);

        return new CompanionKindCounts
        {
            Kind = kind,
            Entries = entries,
            Slots = slots,
            MatchedSlots = matchedSlots,
            DanglingSlots = slots - matchedSlots,
        };
    }

    private CompanionKindCounts()
    {
    }

    protected override IEnumerable<object> GetAtomicValues()
    {
        yield return Kind;
        yield return Entries;
        yield return Slots;
        yield return MatchedSlots;
        yield return DanglingSlots;
    }
}
