using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.ValueObjects;

namespace LotroKoniecDev.TranslationSystem.API.Parsing.Companion;

/// <summary>
/// A kind that needs no code of its own (spec 0008): a text is every value that is a key of a game text, and its role
/// is the name of its attribute. Plain words in such a place are no text of the game. In <c>items.xml</c> they are
/// "-" and a few notes of its developers.
/// </summary>
internal sealed record HarvestedRecordMap(
    string FileName,
    string RecordName,
    CatalogKind Kind,
    string IdAttribute,
    string NameAttribute,
    string CategoryAttribute,
    string CategoryListName,
    string? NoCategoryNumber,
    long? NameGossipId) : ICompanionRecordMap
{
    /// <summary>
    /// An attribute name that is too long for a role gives none, and neither does our own word for a name that we found:
    /// a read hides such a slot when it has no live row. The text then counts as one in an unknown place.
    /// </summary>
    public CatalogTextRole? FindRole(string place, string value)
    {
        if (!CompanionTokenParser.LooksLikeToken(value))
        {
            return null;
        }

        Result<CatalogTextRole> roleResult = CatalogTextRole.Create(place[(place.LastIndexOf('@') + 1)..]);

        return roleResult.IsSuccess && roleResult.Value != CompanionTextRoles.FoundName ? roleResult.Value : null;
    }

    public bool IsLeftOutOnPurpose(string place) => false;
}
