using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Texts;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;

/// <summary>
/// The text options of the catalog lists.
/// </summary>
internal static class CatalogQueryText
{
    /// <summary>
    /// Cleaned as the catalog cleans the names it stores, so a name with a line break matches the way a page shows
    /// it. PostgreSQL refuses a NUL in any text. Blank when there is nothing to look for.
    /// </summary>
    public static string Clean(string? value) =>
        OneLineText.From(UnsupportedCharacters.RemoveFrom(value) ?? string.Empty);

    /// <summary>
    /// The stored spelling of the kind, without regard to letter case, or <c>null</c> when no entry has it. Kinds
    /// are data, so an unknown one is no error (ADR-0086 §7). A blank kind means quests.
    /// </summary>
    public static async Task<string?> FindStoredKindAsync(
        IApplicationReadDbContext readDbContext,
        string? kind,
        CancellationToken cancellationToken)
    {
        string askedKind = Clean(kind);
        string lowerCaseKind = (askedKind.Length > 0 ? askedKind : nameof(CatalogKind.Quest)).ToLowerInvariant();

        return await readDbContext.CatalogEntries
            .Where(entry => entry.Kind.ToLower() == lowerCaseKind)
            .Select(entry => entry.Kind)
            .FirstOrDefaultAsync(cancellationToken);
    }
}
