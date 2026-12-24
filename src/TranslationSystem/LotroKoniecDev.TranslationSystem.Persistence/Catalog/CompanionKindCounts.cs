using LotroKoniecDev.SharedKernel.Guards;
using LotroKoniecDev.TranslationSystem.Primitives.Catalog.Enums;

namespace LotroKoniecDev.TranslationSystem.Persistence.Catalog;

/// <summary>
/// What one import brought for one kind. The property names are the keys of the stored JSON, so a
/// rename is a schema change (ADR-0086).
/// </summary>
public sealed record CompanionKindCounts
{
    public string Kind { get; private init; } = null!;
    public int Entries { get; private init; }
    public int Slots { get; private init; }

    /// <summary>
    /// Slots whose text we had at the time of the import.
    /// </summary>
    public int MatchedSlots { get; private init; }

    /// <summary>
    /// Slots whose text we did not have. Some are normal: their files and our export can come from
    /// different game versions.
    /// </summary>
    public int DanglingSlots { get; private init; }

    public static CompanionKindCounts Create(CatalogKind kind, int entries, int slots, int matchedSlots)
    {
        Ensure.IsValidNonDefaultEnum(kind);
        ArgumentOutOfRangeException.ThrowIfNegative(entries);
        ArgumentOutOfRangeException.ThrowIfNegative(matchedSlots);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(matchedSlots, slots);

        return new CompanionKindCounts
        {
            Kind = kind.ToString(),
            Entries = entries,
            Slots = slots,
            MatchedSlots = matchedSlots,
            DanglingSlots = slots - matchedSlots,
        };
    }

    private CompanionKindCounts()
    {
    }
}
