using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Guards;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Services;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Entities;

/// <summary>
/// One thing a player knows by name, such as a quest, a deed or an item, with the texts that belong to it
/// (spec 0008, ADR-0086). It comes from the LOTRO Companion files. An import replaces all entries of a
/// kind, and nobody edits one, so it never changes after <see cref="Create"/>.
/// </summary>
public sealed class CatalogEntry : AggregateRoot<CatalogEntryId>
{
    private readonly List<CatalogTextSlot> _textSlots;

    public CatalogEntryDid Did { get; }
    public CatalogKind Kind { get; }
    public CatalogEntryName Name { get; }
    public CatalogEntryCategory? Category { get; }

    /// <summary>
    /// Kept as the source file gives it. Two values below zero are codes, not levels: -1 is the level of the
    /// character and -2 the level of the skirmish (spec 0008).
    /// </summary>
    public int? Level { get; }

    /// <summary>
    /// The texts in their order. A database load has no order, so every access sorts them.
    /// </summary>
    public IReadOnlyList<CatalogTextSlot> TextSlots => [.. _textSlots.OrderBy(textSlot => textSlot.SortOrder)];

    /// <summary>
    /// The place of a text in <paramref name="texts"/> is its order, so an order cannot repeat (ADR-0086).
    /// </summary>
    public static Result<CatalogEntry> Create(
        CatalogEntryDid did,
        CatalogKind kind,
        CatalogEntryName name,
        CatalogEntryCategory? category,
        int? level,
        IReadOnlyList<CatalogText> texts)
    {
        ArgumentNullException.ThrowIfNull(did);
        Ensure.IsValidNonDefaultEnum(kind);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(texts);

        if (texts.Count is 0)
        {
            return Result.Failure<CatalogEntry>(DomainErrors.CatalogEntry.TextSlotsProperty.Empty);
        }

        CatalogEntryId id = CatalogEntryId.Create();
        List<CatalogTextSlot> textSlots = [.. texts.Select((text, position) => CatalogTextSlot.Create(id, text, position))];

        CatalogEntry instance = new(id, did, kind, name, category, level, textSlots);

        return Result.Success(instance);
    }

    private CatalogEntry(
        CatalogEntryId id,
        CatalogEntryDid did,
        CatalogKind kind,
        CatalogEntryName name,
        CatalogEntryCategory? category,
        int? level,
        List<CatalogTextSlot> textSlots) : base(id)
    {
        Did = did;
        Kind = kind;
        Name = name;
        Category = category;
        Level = level;
        _textSlots = textSlots;
    }

    private CatalogEntry()
    {
        Did = null!;
        Name = null!;
        _textSlots = [];
    }
}
