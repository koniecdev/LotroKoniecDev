using LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.CatalogEntryAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslationAggregate;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared;

internal static class CatalogProgressTestData
{
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 0, 0, 0, TimeSpan.Zero);

    /// <param name="openCatalog">Runs once per count, right before its query.</param>
    public static CatalogProgressSnapshot CreateSnapshot(
        Func<IApplicationReadDbContext> openCatalog,
        ILogger<CatalogProgressSnapshot>? logger = null) =>
        new(
            TestReadScopeFactory.Create(openCatalog),
            Substitute.For<IHostApplicationLifetime>(),
            logger ?? NullLogger<CatalogProgressSnapshot>.Instance);

    /// <summary>
    /// One named text per status, and <c>null</c> for a text with no row. Every entry has a file of its own.
    /// </summary>
    public static IApplicationReadDbContext CatalogOf(
        params (string Kind, int Did, TranslationStatus?[] Texts)[] entries) =>
        CatalogOf([.. entries.Select(entry => (entry.Kind, entry.Did, (string?)null, entry.Texts))]);

    /// <inheritdoc cref="CatalogOf((string, int, TranslationStatus?[])[])"/>
    public static IApplicationReadDbContext CatalogOf(
        params (string Kind, int Did, string? Category, TranslationStatus?[] Texts)[] entries)
    {
        GameVersionId versionId = GameVersionId.Create();
        List<CatalogEntryReadModel> catalogEntries = [];
        List<TranslationReadModel> rows = [];

        foreach ((int index, (string kind, int did, string? category, TranslationStatus?[] texts)) in entries.Index())
        {
            int fileId = 620756992 + index;
            CatalogEntryId entryId = CatalogEntryId.Create();
            catalogEntries.Add(new CatalogEntryReadModel(entryId, did, kind, $"{kind} {did}", category, Level: null)
            {
                TextSlots =
                [
                    .. texts.Select((_, gossipId) => new CatalogTextSlotReadModel(
                        CatalogTextSlotId.Create(), entryId, "Objective", null, gossipId, fileId, gossipId))
                ]
            });
            rows.AddRange(texts.Index()
                .Where(text => text.Item is not null)
                .Select(text => new TranslationReadModel(
                    TranslationId.Create(),
                    fileId,
                    text.Index,
                    "English",
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    text.Item!.Value,
                    versionId,
                    null,
                    null,
                    Now,
                    Now)));
        }

        return new FakeReadDbContext(rows, catalogEntries: catalogEntries);
    }

    /// <summary>One quest. The count of its approved texts is how a test tells one count from another.</summary>
    public static IApplicationReadDbContext QuestWith(int approvedTexts) =>
        CatalogOf(("Quest", 1, [.. Enumerable.Repeat<TranslationStatus?>(TranslationStatus.Approved, approvedTexts)]));
}
