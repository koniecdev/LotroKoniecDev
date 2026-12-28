using LotroKoniecDev.TranslationSystem.Contracts.Glossary;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Glossary;

/// <summary>
/// The terms travel with the row (ADR-0090), so every answer that holds a row's detail has them. The matcher
/// has its own unit tests; here the database picks the candidates.
/// </summary>
[Collection("TranslationApi")]
public sealed class GlossaryTermsInTranslationDetailTests : IAsyncLifetime
{
    private const int FileId = 620756992;
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 0, 0, 0, TimeSpan.Zero);

    private readonly TranslationSystemApiFactory _factory;
    private GameVersionId _versionId;

    public async Task InitializeAsync()
    {
        await _factory.ResetDatabaseAsync(GlossaryCalls.TruncateSql);

        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        GameVersion gameVersion = GameVersion.Create(LotroNotationVersion.Create("48.0").Value, Now, []).Value;
        dbContext.GameVersions.Add(gameVersion);
        await dbContext.SaveChangesAsync();
        _versionId = gameVersion.Id;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Get_RightAfterAReviewerAddedATerm_ShouldBringIt()
    {
        // Arrange
        using HttpClient reviewer = _factory.ReviewerClient();
        TranslationId rowId = await SeedAsync(1, "Speak with Shirriff Bunce.");
        (await GetDetailAsync(rowId)).GlossaryTerms.ShouldBeEmpty();
        GlossaryEntryResponse entry = await reviewer.AddTermAsync(
            "Shirriff", "Szeryf", "strażnik porządku", ["Szeryfka"], warnsWhenMissing: false);

        // Act
        TranslationDetailResponse detail = await GetDetailAsync(rowId);

        // Assert
        GlossaryTermResponse term = detail.GlossaryTerms.ShouldHaveSingleItem();
        term.EntryId.ShouldBe(entry.Id);
        term.EnglishTerm.ShouldBe("Shirriff");
        term.PolishTerm.ShouldBe("Szeryf");
        term.Note.ShouldBe("strażnik porządku");
        term.OtherPolishForms.ShouldBe(["Szeryfka"]);
        term.WarnsWhenMissing.ShouldBeFalse();
    }

    [Fact]
    public async Task Get_ATermWithTwoEntries_ShouldBringBothWithTheirNotes()
    {
        // Arrange
        using HttpClient reviewer = _factory.ReviewerClient();
        await reviewer.AddTermAsync("Stout-axe", "Krzepki Topór", "lud");
        await reviewer.AddTermAsync("Stout-axe", "mocny topór", "broń");
        TranslationId rowId = await SeedAsync(1, "Stout-axe[D]");

        // Act
        TranslationDetailResponse detail = await GetDetailAsync(rowId);

        // Assert
        detail.GlossaryTerms.Select(term => (term.PolishTerm, term.Note))
            .ShouldBe([("Krzepki Topór", "lud"), ("mocny topór", "broń")]);
    }

    [Fact]
    public async Task Get_AfterTheTermWasRemoved_ShouldNotBringIt()
    {
        // Arrange
        using HttpClient reviewer = _factory.ReviewerClient();
        GlossaryEntryResponse entry = await reviewer.AddTermAsync("Shirriff", "Szeryf");
        TranslationId rowId = await SeedAsync(1, "Speak with Shirriff Bunce.");
        await reviewer.DeleteAsync(GlossaryCalls.RouteOf(entry.Id));

        // Act
        TranslationDetailResponse detail = await GetDetailAsync(rowId);

        // Assert
        detail.GlossaryTerms.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("… Trainer", "Hunter Trainer")]
    [InlineData("Order of the Eye", @"the ORDER of\nthe Eye")]
    [InlineData("100% Morale", "Restores 100% morale")]
    [InlineData("Watch_er", "The watch_er waits")]
    [InlineData("Hunter’s Pond", "Near the Hunter's Pond")]
    [InlineData("Hunter's\u200B Pond", "Near the Hunter's Pond")]
    [InlineData("Trainer ...", "Hunter Trainer")]
    public async Task Get_ATermTheDatabaseMustReadLiterally_ShouldBringIt(string term, string sourceText)
    {
        // Arrange
        GlossaryEntryResponse added = await _factory.ReviewerClient().AddTermAsync(term, "polski termin");
        TranslationId rowId = await SeedAsync(1, sourceText);

        // Act
        TranslationDetailResponse detail = await GetDetailAsync(rowId);

        // Assert
        detail.GlossaryTerms.ShouldHaveSingleItem().EnglishTerm.ShouldBe(added.EnglishTerm);
    }

    [Theory]
    [InlineData("100% Morale", "Restores 1000 morale")]
    [InlineData("Watch_er", "The watcher waits")]
    public async Task Get_ASignThatIsAWildcardInSql_ShouldMatchOnlyItself(string term, string sourceText)
    {
        // Arrange
        await _factory.ReviewerClient().AddTermAsync(term, "polski termin");
        TranslationId rowId = await SeedAsync(1, sourceText);

        // Act
        TranslationDetailResponse detail = await GetDetailAsync(rowId);

        // Assert
        detail.GlossaryTerms.ShouldBeEmpty();
    }

    [Fact]
    public async Task Save_ShouldAnswerWithTheTermsOfTheRow()
    {
        // Arrange
        await _factory.ReviewerClient().AddTermAsync("Shirriff", "Szeryf");
        TranslationId rowId = await SeedAsync(1, "Speak with Shirriff Bunce.");

        // Act
        HttpResponseMessage response = await _factory.TranslatorClient().SaveTranslatedTextAsync(
            rowId, "Porozmawiaj ze stróżem.", await _factory.ShownTextTagAsync(rowId));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        TranslationDetailResponse? detail =
            await response.Content.ReadFromJsonAsync<TranslationDetailResponse>(GlossaryCalls.JsonOptions);
        detail.ShouldNotBeNull();
        detail.GlossaryTerms.ShouldHaveSingleItem().PolishTerm.ShouldBe("Szeryf");
    }

    [Fact]
    public async Task FillIdentical_ShouldAnswerWithTheTermsOfTheRow()
    {
        // Arrange
        await _factory.ReviewerClient().AddTermAsync("Shirriff", "Szeryf");
        TranslationId rowId = await SeedAsync(1, "Speak with Shirriff Bunce.");
        await SeedAsync(2, "Speak with Shirriff Bunce.");

        // Act
        HttpResponseMessage response = await _factory.TranslatorClient().SendWithTextTagAsync(
            HttpMethod.Post,
            $"/api/v1/translations/{rowId.Value}/fill-identical",
            new FillIdenticalTranslationsRequest("Porozmawiaj z Szeryfem."),
            await _factory.ShownTextTagAsync(rowId));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        FillIdenticalTranslationsResponse? filled =
            await response.Content.ReadFromJsonAsync<FillIdenticalTranslationsResponse>(GlossaryCalls.JsonOptions);
        filled.ShouldNotBeNull();
        filled.Translation.GlossaryTerms.ShouldHaveSingleItem().PolishTerm.ShouldBe("Szeryf");
    }

    public GlossaryTermsInTranslationDetailTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    private async Task<TranslationDetailResponse> GetDetailAsync(TranslationId id) =>
        (await _factory.TranslatorClient().GetFromJsonAsync<TranslationDetailResponse>(
            $"/api/v1/translations/{id.Value}", GlossaryCalls.JsonOptions))!;

    private async Task<TranslationId> SeedAsync(int gossipId, string source)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = Translation.Create(
            FragmentKey.Create(FileId, gossipId).Value, TranslationSource.Create(source, null, null).Value, _versionId, Now).Value;
        dbContext.Translations.Add(row);
        await dbContext.SaveChangesAsync();
        return row.Id;
    }
}
