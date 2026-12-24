using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Services;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Entities;

/// <summary>
/// One place in a catalog entry that holds a text, such as the description of a quest. It names the
/// translation row by the game's key, and that row may be missing (spec 0008). Only its
/// <see cref="CatalogEntry"/> creates one.
/// </summary>
public sealed class CatalogTextSlot : Entity<CatalogTextSlotId>
{
    public CatalogEntryId EntryId { get; }
    public CatalogTextRole Role { get; }
    public int? ObjectiveIndex { get; }
    public int SortOrder { get; }
    public FragmentKey FragmentKey { get; }

    internal static CatalogTextSlot Create(CatalogEntryId entryId, CatalogText text, int sortOrder)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(text.Role);
        ArgumentNullException.ThrowIfNull(text.FragmentKey);

        // A copy for each slot, because EF tracks this key by reference: one object in two slots would leave
        // the first row without a key.
        FragmentKey ownKey = FragmentKey.Create(text.FragmentKey.FileId, text.FragmentKey.GossipId).Value;

        return new CatalogTextSlot(
            CatalogTextSlotId.Create(), entryId, text.Role, text.ObjectiveIndex, sortOrder, ownKey);
    }

    private CatalogTextSlot(
        CatalogTextSlotId id,
        CatalogEntryId entryId,
        CatalogTextRole role,
        int? objectiveIndex,
        int sortOrder,
        FragmentKey fragmentKey) : base(id)
    {
        EntryId = entryId;
        Role = role;
        ObjectiveIndex = objectiveIndex;
        SortOrder = sortOrder;
        FragmentKey = fragmentKey;
    }

    private CatalogTextSlot()
    {
        Role = null!;
        FragmentKey = null!;
    }
}
