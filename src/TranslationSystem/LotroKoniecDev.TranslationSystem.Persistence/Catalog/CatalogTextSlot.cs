using LotroKoniecDev.SharedKernel.Guards;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;

namespace LotroKoniecDev.TranslationSystem.Persistence.Catalog;

/// <summary>
/// One place in a catalog entry that holds a text, such as the description of a quest. It names the
/// translation row by the game's key, and that row may be missing (spec 0008).
/// </summary>
public sealed class CatalogTextSlot
{
    public const int RoleMaxLength = 50;

    public CatalogTextSlotId Id { get; }
    public CatalogEntryId EntryId { get; }

    /// <summary>
    /// What the text is for: a fixed list for quests and deeds, the name of the XML attribute for the
    /// other kinds.
    /// </summary>
    public string Role { get; }

    public int? ObjectiveIndex { get; }
    public int SortOrder { get; }
    public int FileId { get; }
    public long GossipId { get; }

    public static Result<CatalogTextSlot> Create(
        CatalogEntryId entryId,
        string role,
        int? objectiveIndex,
        int sortOrder,
        FragmentKey fragmentKey)
    {
        Ensure.NotEmpty(entryId);
        ArgumentNullException.ThrowIfNull(fragmentKey);

        role = UnsupportedCharacters.RemoveFrom(role);

        if (string.IsNullOrWhiteSpace(role))
        {
            return Result.Failure<CatalogTextSlot>(DomainErrors.CatalogTextSlot.RoleProperty.NullOrEmpty);
        }

        role = role.Trim();

        if (role.Length > RoleMaxLength)
        {
            return Result.Failure<CatalogTextSlot>(
                DomainErrors.CatalogTextSlot.RoleProperty.LongerThanAllowed(RoleMaxLength));
        }

        CatalogTextSlot instance = new(CatalogTextSlotId.Create(), entryId, role, objectiveIndex, sortOrder, fragmentKey);

        return Result.Success(instance);
    }

    private CatalogTextSlot(
        CatalogTextSlotId id,
        CatalogEntryId entryId,
        string role,
        int? objectiveIndex,
        int sortOrder,
        FragmentKey fragmentKey)
    {
        Id = id;
        EntryId = entryId;
        Role = role;
        ObjectiveIndex = objectiveIndex;
        SortOrder = sortOrder;
        FileId = fragmentKey.FileId;
        GossipId = fragmentKey.GossipId;
    }

    private CatalogTextSlot()
    {
        Role = null!;
    }
}
