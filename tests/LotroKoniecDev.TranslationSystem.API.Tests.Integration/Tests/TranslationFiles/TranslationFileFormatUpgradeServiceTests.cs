using System.Security.Cryptography;
using System.Text;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.TranslationSystem.API.Features.TranslationFiles;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Services;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using LotroKoniecDev.TranslationSystem.Projections;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.TranslationFiles;

/// <summary>
/// The rebuild at every start (ADR-0047, amendment of 2026-12-19), against real PostgreSQL: only a real
/// database proves that the read of the stored files translates to SQL, and the service would hide that
/// failure in a log line. The service only schedules, so each test waits for the rebuild worker.
/// </summary>
[Collection("TranslationApi")]
public sealed class TranslationFileFormatUpgradeServiceTests : IAsyncLifetime
{
    private const int FileId = 620756992;
    private const string Route = "/api/v1/translation-files/pl";
    private static readonly DateTimeOffset Now = new(2026, 8, 17, 0, 0, 0, TimeSpan.Zero);

    private readonly TranslationSystemApiFactory _factory;
    private GameVersionId _versionId;
    private TranslatorId _submitterId;

    public TranslationFileFormatUpgradeServiceTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    public async Task InitializeAsync()
    {
        await _factory.ResetDatabaseAsync(
            "TRUNCATE translation.\"Translations\", translation.\"GameVersions\", translation.\"TranslationArtifacts\", translation.\"Translators\" CASCADE;");

        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        GameVersion gameVersion = GameVersion.Create(LotroNotationVersion.Create("49.1").Value, Now).Value;
        dbContext.GameVersions.Add(gameVersion);

        Translator submitter = Translator.Create(
            IdentityId.Create(), DisplayName.Create("Seed Author").Value, email: null, Now).Value;
        dbContext.Translators.Add(submitter);

        await dbContext.SaveChangesAsync();
        _versionId = gameVersion.Id;
        _submitterId = submitter.Id;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task UpgradeAsync_WithAnArtifactPredatingTheColumn_ShouldRegenerateItWithTheDigest()
    {
        // Arrange: the state a deploy lands in: approved rows and a six-column artifact.
        await SeedApprovedAsync(gossipId: 1, polish: "Alfa", english: "Alpha source");
        await StoreArtifactAsync($"{FileId}||1||Alfa||NULL||NULL||1\r\n");

        // Act
        await UpgradeAsync();

        // Assert
        string body = await (await _factory.CreateClient().GetAsync(Route)).Content.ReadAsStringAsync();
        body.ShouldBe($"{FileId}||1||Alfa||NULL||NULL||1||{SourceHash.Compute("Alpha source", null, null).ToWireDigest()}\r\n");
    }

    [Fact]
    public async Task UpgradeAsync_WithAStoredFileInTheCurrentFormat_ShouldStillRebuildItWithTheOlderTexts()
    {
        // Arrange: a file with the seventh column but without #older lines. Its content alone cannot show
        // that a line is missing, so the start rebuilds every stored file (#1728).
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = Translation.CreateUntranslated(
            FragmentKey.Create(FileId, 1).Value,
            TranslationSource.Create("Manage Plugins", null, null).Value,
            _versionId,
            Now).Value;
        await dbContext.SeedApprovedTextAsync(row, "Zarzadzaj Wtyczkami", _submitterId, _submitterId, Now);
        await dbContext.SeedApprovedTextAsync(row, "Panel Wtyczek", _submitterId, _submitterId, Now.AddDays(7));
        string englishDigest = SourceHash.Compute("Manage Plugins", null, null).ToWireDigest();
        await StoreArtifactAsync($"{FileId}||1||Panel Wtyczek||NULL||NULL||1||{englishDigest}\r\n");

        // Act
        await UpgradeAsync();

        // Assert
        string body = await (await _factory.CreateClient().GetAsync(Route)).Content.ReadAsStringAsync();
        body.ShouldBe(
            $"{FileId}||1||Panel Wtyczek||NULL||NULL||1||{englishDigest}\r\n"
            + $"#older||{FileId}||1||{SourceHash.ComputeExportForm("Zarzadzaj Wtyczkami", 0).ToWireDigest()}\r\n");
    }

    [Fact]
    public async Task UpgradeAsync_WithNoArtifactStoredYet_ShouldDoNothing()
    {
        // Arrange: a fresh deployment; building here would race the ordinary rebuild.
        await SeedApprovedAsync(gossipId: 1, polish: "Alfa", english: "Alpha source");

        // Act
        await UpgradeAsync();

        // Assert
        (await _factory.CreateClient().GetAsync(Route)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    private async Task UpgradeAsync()
    {
        TranslationFileFormatUpgradeService service = _factory.Services
            .GetServices<IHostedService>()
            .OfType<TranslationFileFormatUpgradeService>()
            .Single();

        await service.UpgradeAsync(CancellationToken.None);
        await _factory.WaitForArtifactRebuildQuiesceAsync();
    }

    private async Task StoreArtifactAsync(string content)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        string contentHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
        dbContext.Set<PrecomputedTranslationFile>()
            .Add(PrecomputedTranslationFile.Create("pl", content, contentHash, Now));

        await dbContext.SaveChangesAsync();
    }

    private async Task SeedApprovedAsync(int gossipId, string polish, string english)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        Translation row = Translation.CreateUntranslated(
            FragmentKey.Create(FileId, gossipId).Value,
            TranslationSource.Create(english, null, null).Value,
            _versionId,
            Now).Value;
        await dbContext.SeedApprovedTextAsync(row, polish, _submitterId, _submitterId, Now);
    }
}
