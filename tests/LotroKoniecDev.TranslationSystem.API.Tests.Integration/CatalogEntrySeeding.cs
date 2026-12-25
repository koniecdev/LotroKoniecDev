using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Services;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration;

/// <summary>Seeds a catalog entry through the domain, its texts in the given order (ADR-0086).</summary>
internal static class CatalogEntrySeeding
{
    extension(ApplicationWriteDbContext dbContext)
    {
        public async Task<CatalogEntry> SeedCatalogEntryAsync(
            CatalogKind kind,
            int did,
            string name,
            (string Role, int? ObjectiveIndex, int FileId, long GossipId)[] texts,
            string? category = null,
            int? level = null)
        {
            CatalogEntry entry = CatalogEntry.Create(
                CatalogEntryDid.Create(did).Value,
                kind,
                CatalogEntryName.Create(name).Value,
                category is null ? null : CatalogEntryCategory.Create(category).Value,
                level,
                [.. texts.Select(text => new CatalogText(
                    CatalogTextRole.Create(text.Role).Value,
                    text.ObjectiveIndex,
                    FragmentKey.Create(text.FileId, text.GossipId).Value))]).Value;
            dbContext.CatalogEntries.Add(entry);
            await dbContext.SaveChangesAsync();
            return entry;
        }
    }
}
