using LotroKoniecDev.SharedKernel.Guards;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Catalog.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Catalog;
using LotroKoniecDev.TranslationSystem.Primitives.Catalog.Enums;

namespace LotroKoniecDev.TranslationSystem.Persistence.Catalog;

/// <summary>
/// One thing a player knows by name, such as a quest, a deed or an item, imported from the LOTRO
/// Companion files (spec 0008). It is reference data, not an aggregate: an import replaces all entries
/// of a kind, and nobody edits one (ADR-0086).
/// </summary>
public sealed class CatalogEntry
{
    public const int KindMaxLength = 50;
    public const int NameMaxLength = 256;
    public const int CategoryMaxLength = 100;

    public CatalogEntryId Id { get; }
    public int Did { get; }
    public string Kind { get; }
    public string Name { get; }
    public string? Category { get; }

    /// <summary>
    /// Can be below zero: the game has quests of level -2.
    /// </summary>
    public int? Level { get; }

    /// <remarks>
    /// It cleans and checks what the database would refuse, because the import writes these rows with
    /// <c>COPY</c>, where a bad value is a server error, not a refused upload (ADR-0086).
    /// </remarks>
    public static Result<CatalogEntry> Create(
        CatalogEntryDid did,
        CatalogKind kind,
        string name,
        string? category,
        int? level)
    {
        ArgumentNullException.ThrowIfNull(did);
        Ensure.IsValidNonDefaultEnum(kind);

        name = UnsupportedCharacters.RemoveFrom(name);

        if (string.IsNullOrWhiteSpace(name))
        {
            return Result.Failure<CatalogEntry>(DomainErrors.CatalogEntry.NameProperty.NullOrEmpty);
        }

        name = ToOneLine(name);

        if (name.Length > NameMaxLength)
        {
            return Result.Failure<CatalogEntry>(DomainErrors.CatalogEntry.NameProperty.LongerThanAllowed(NameMaxLength));
        }

        if (category is not null)
        {
            category = UnsupportedCharacters.RemoveFrom(category);

            if (string.IsNullOrWhiteSpace(category))
            {
                return Result.Failure<CatalogEntry>(DomainErrors.CatalogEntry.CategoryProperty.Blank);
            }

            category = ToOneLine(category);

            if (category.Length > CategoryMaxLength)
            {
                return Result.Failure<CatalogEntry>(
                    DomainErrors.CatalogEntry.CategoryProperty.LongerThanAllowed(CategoryMaxLength));
            }
        }

        CatalogEntry instance = new(CatalogEntryId.Create(), did, kind, name, category, level);

        return Result.Success(instance);
    }

    private CatalogEntry(
        CatalogEntryId id,
        CatalogEntryDid did,
        CatalogKind kind,
        string name,
        string? category,
        int? level)
    {
        Id = id;
        Did = did.Value;
        Kind = kind.ToString();
        Name = name;
        Category = category;
        Level = level;
    }

    private CatalogEntry()
    {
        Kind = null!;
        Name = null!;
    }

    /// <summary>
    /// Some names in the game hold a line break. A page shows it as a space, so a search for the name as
    /// the page shows it must find a space too.
    /// </summary>
    private static string ToOneLine(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
