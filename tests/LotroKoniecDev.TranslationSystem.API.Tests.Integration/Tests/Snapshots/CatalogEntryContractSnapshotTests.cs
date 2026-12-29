using System.Net.Http.Headers;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Snapshots;

/// <summary>
/// Pins the whole shape of a catalog entry and of the catalog list (#571): names, nesting, JSON types and every
/// link. The rules stay in <c>GetCatalogEntryTests</c> and <c>ListCatalogEntriesTests</c>.
/// </summary>
/// <remarks>
/// Three texts let one fixture cover a row with a proposal to approve, a row full of nulls and a missing row.
/// </remarks>
[Collection("TranslationApi")]
public sealed class CatalogEntryContractSnapshotTests : IAsyncLifetime
{
    private const int FileId = 620756992;
    private const string EntryRoute = "/api/v1/catalog-entries/Quest/1879048439";

    /// <summary>Shared by the seed and the wire-encoding assert, so they cannot drift.</summary>
    private const string SeededPolish = "Witaj w Śródziemiu!";
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 0, 0, 0, TimeSpan.Zero);

    private readonly TranslationSystemApiFactory _factory;

    public async Task InitializeAsync()
    {
        await _factory.ResetDatabaseAsync(
            "TRUNCATE translation.\"Translations\", translation.\"GameVersions\", translation.\"TranslationArtifacts\", translation.\"Translators\" CASCADE;");

        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        GameVersion gameVersion = GameVersion.Create(LotroNotationVersion.Create("50.4").Value, Now, []).Value;
        dbContext.GameVersions.Add(gameVersion);
        Translator translator = Translator.Create(
            IdentityId.Create(), DisplayName.Create("Seed Author").Value, email: null, Now).Value;
        dbContext.Translators.Add(translator);

        Translation draft = Untranslated(gossipId: 1, "Welcome to Middle-earth!", gameVersion);
        dbContext.Translations.AddRange(draft, Untranslated(gossipId: 2, "The road goes ever on.", gameVersion));
        await dbContext.SaveChangesAsync();
        await dbContext.SeedProposalAsync(draft, SeededPolish, translator.Id, Now);

        await dbContext.SeedCatalogEntryAsync(
            CatalogKind.Quest,
            1879048439,
            "The Bird and Baby",
            [("Name", null, FileId, 1), ("Objective", 1, FileId, 2), ("ObjectiveDialog", 1, FileId, 3)],
            category: "Shire",
            level: 12);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task GetCatalogEntry_AsAdmin_MatchesTheHateoasContract()
    {
        using HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TranslationSystemApiFactory.CreateAccessToken(AuthConstants.Roles.Admin));

        using HttpResponseMessage response = await ApiSnapshot.GetHateoasAsync(client, EntryRoute);
        string body = await ApiSnapshot.IndentAsync(response);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType.ShouldNotBeNull().MediaType.ShouldBe(MediaTypes.HateoasJson);
        await ApiSnapshot.ShouldServeUnescapedUtf8Async(response, SeededPolish);
        await Verifier.Verify(body, "json");
    }

    [Fact]
    public async Task GetCatalogEntry_Anonymously_MatchesThePublicHateoasContract()
    {
        // The rows carry no links and no author (#1543), as on the public list.
        using HttpClient client = _factory.CreateClient();

        using HttpResponseMessage response = await ApiSnapshot.GetHateoasAsync(client, EntryRoute);
        string body = await ApiSnapshot.IndentAsync(response);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        await Verifier.Verify(body, "json");
    }

    [Fact]
    public async Task ListCatalogEntries_AsTranslator_MatchesTheHateoasContract()
    {
        using HttpClient client = _factory.TranslatorClient();

        using HttpResponseMessage response = await ApiSnapshot.GetHateoasAsync(client, "/api/v1/catalog-entries");
        string body = await ApiSnapshot.IndentAsync(response);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType.ShouldNotBeNull().MediaType.ShouldBe(MediaTypes.HateoasJson);
        await Verifier.Verify(body, "json");
    }

    public CatalogEntryContractSnapshotTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    private static Translation Untranslated(int gossipId, string source, GameVersion gameVersion) =>
        Translation.Create(
            FragmentKey.Create(FileId, gossipId).Value,
            TranslationSource.Create(source, null, null).Value,
            gameVersion.Id,
            Now).Value;
}
