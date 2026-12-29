using LotroKoniecDev.TranslationSystem.API.Features.Progress;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslationAggregate;
using Microsoft.Extensions.Hosting;
using NSubstitute;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared;

internal static class PublicProgressTestData
{
    private static readonly DateTimeOffset Now = new(2026, 12, 29, 0, 0, 0, TimeSpan.Zero);

    /// <param name="openCatalog">Runs once per count, right before its queries.</param>
    /// <param name="applicationStopped">Cancelled once the host has stopped.</param>
    public static PublicProgressSnapshot CreateSnapshot(
        Func<IApplicationReadDbContext> openCatalog,
        CancellationToken applicationStopped = default)
    {
        IHostApplicationLifetime applicationLifetime = Substitute.For<IHostApplicationLifetime>();
        applicationLifetime.ApplicationStopped.Returns(applicationStopped);

        return new PublicProgressSnapshot(TestReadScopeFactory.Create(openCatalog), applicationLifetime);
    }

    /// <summary>The row count is how a test tells one count from another.</summary>
    public static IApplicationReadDbContext CatalogOf(int approvedRows)
    {
        GameVersionId versionId = GameVersionId.Create();

        return new FakeReadDbContext(Enumerable.Range(1, approvedRows).Select(gossipId => new TranslationReadModel(
            TranslationId.Create(),
            620756992,
            gossipId,
            $"source-{gossipId}",
            null,
            null,
            "Polski tekst",
            null,
            null,
            null,
            TranslationStatus.Approved,
            versionId,
            null,
            null,
            Now,
            Now)));
    }
}
