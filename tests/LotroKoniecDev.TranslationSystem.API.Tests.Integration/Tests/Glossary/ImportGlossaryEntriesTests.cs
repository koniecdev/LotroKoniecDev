using System.Text;
using System.Text.Json;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Glossary;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate.Enums;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Glossary;

[Collection("TranslationApi")]
public sealed class ImportGlossaryEntriesTests : IAsyncLifetime
{
    private const int TermsInTheLoadFile = 342;

    private readonly TranslationSystemApiFactory _factory;

    public Task InitializeAsync() => _factory.ResetDatabaseAsync(GlossaryCalls.TruncateSql);

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Import_TheLoadFileOfTheRepoTwice_ShouldAddEveryTermOnceWithItsHistoryRow()
    {
        // Arrange
        using HttpClient client = _factory.AdminClient();
        ImportGlossaryEntriesRequest request = new(ReadLoadFile());

        // Act
        ImportGlossaryEntriesResponse first = await ImportAsync(client, request);
        ImportGlossaryEntriesResponse second = await ImportAsync(client, request);

        // Assert
        first.ShouldBe(new ImportGlossaryEntriesResponse(Added: TermsInTheLoadFile, AlreadyPresent: 0));
        second.ShouldBe(new ImportGlossaryEntriesResponse(Added: 0, AlreadyPresent: TermsInTheLoadFile));
        (await client.GetTermsAsync()).TotalCount.ShouldBe(TermsInTheLoadFile);

        PaginationResponse<GlossaryChangeResponse> changes = await client.GetChangesAsync();
        changes.TotalCount.ShouldBe(TermsInTheLoadFile);
        changes.Items.ShouldAllBe(change => change.Kind == GlossaryChangeKind.Created && change.Author.DisplayName.Length > 0);
    }

    [Fact]
    public async Task Import_TheLoadFileOfTheRepo_ShouldShowEveryAddedTermOnceInTheHistoryPages()
    {
        // Arrange: one import gives all its changes the same time, so only the id keeps the pages apart.
        using HttpClient client = _factory.AdminClient();
        await ImportAsync(client, new ImportGlossaryEntriesRequest(ReadLoadFile()));

        // Act
        List<GlossaryChangeResponse> changes = [];
        for (int page = 1; page <= 7; page++)
        {
            changes.AddRange((await client.GetChangesAsync($"?page={page}&pageSize=50")).Items);
        }

        // Assert
        changes.Select(change => change.Id).Distinct().Count().ShouldBe(TermsInTheLoadFile);
    }

    [Fact]
    public async Task Import_TheLoadFileOfTheRepo_ShouldStoreEveryValueAsWritten()
    {
        // Arrange
        using HttpClient client = _factory.AdminClient();
        List<CreateGlossaryEntryRequest> entries = ReadLoadFile();

        // Act
        await ImportAsync(client, new ImportGlossaryEntriesRequest(entries));

        // Assert
        List<GlossaryEntryResponse> stored = [];
        for (int page = 1; page <= 4; page++)
        {
            stored.AddRange((await client.GetTermsAsync($"?page={page}")).Items);
        }

        stored.Select(term => Describe(
                term.EnglishTerm, term.PolishTerm, term.Note, term.OtherPolishForms, term.WarnsWhenMissing))
            .ShouldBe(
                entries.Select(entry => Describe(
                    entry.EnglishTerm, entry.PolishTerm, entry.Note, entry.OtherPolishForms ?? [], entry.WarnsWhenMissing)),
                ignoreOrder: true);
    }

    [Fact]
    public async Task Import_APairTwiceInOneList_ShouldAddItOnce()
    {
        // Arrange
        using HttpClient client = _factory.AdminClient();

        // Act
        ImportGlossaryEntriesResponse response = await ImportAsync(client, new ImportGlossaryEntriesRequest(
        [
            new CreateGlossaryEntryRequest("Shirriff", "Szeryf"),
            new CreateGlossaryEntryRequest("SHIRRIFF", "Szeryf"),
        ]));

        // Assert
        response.ShouldBe(new ImportGlossaryEntriesResponse(Added: 1, AlreadyPresent: 1));
        (await client.GetTermsAsync()).TotalCount.ShouldBe(1);
    }

    [Fact]
    public async Task Import_OneBadEntry_ShouldRefuseTheWholeListAndNameTheEntry()
    {
        // Arrange
        using HttpClient client = _factory.AdminClient();

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(GlossaryCalls.ImportRoute, new ImportGlossaryEntriesRequest(
        [
            new CreateGlossaryEntryRequest("Shirriff", "Szeryf"),
            new CreateGlossaryEntryRequest("Bounder", "-"),
        ]));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await GlossaryCalls.ReadErrorCodeAsync(response)).ShouldBe("Glossary.InvalidImportEntry");
        (await response.Content.ReadAsStringAsync()).ShouldContain("Entry 2");
        (await client.GetTermsAsync()).TotalCount.ShouldBe(0);
    }

    [Fact]
    public async Task Import_AnEntryWithAHugeTerm_ShouldQuoteOnlyItsStart()
    {
        // Act: a missing quote in the file can put the rest of it into one term.
        HttpResponseMessage response = await _factory.AdminClient().PostAsJsonAsync(
            GlossaryCalls.ImportRoute,
            new ImportGlossaryEntriesRequest([new CreateGlossaryEntryRequest(new string('a', 300_000), "Szeryf")]));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await GlossaryCalls.ReadDetailAsync(response)).ShouldNotBeNull()
            .ShouldStartWith($"Entry 1 ('{new string('a', 100)}…'): ");
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "entries": [] }""")]
    [InlineData("""{ "entries": [null] }""")]
    [InlineData("""{ "entries": [{ "englishTerm": "Shirriff", "polishTerm": "Szeryf", "otherPolishForms": [null] }] }""")]
    public async Task Import_AListWithNothingToAdd_ShouldReturn400(string json)
    {
        // Arrange
        using StringContent body = new(json, Encoding.UTF8, "application/json");

        // Act
        HttpResponseMessage response = await _factory.AdminClient().PostAsync(GlossaryCalls.ImportRoute, body);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await GlossaryCalls.ReadErrorCodeAsync(response)).ShouldBe("Glossary.Validation");
    }

    [Theory]
    [InlineData("""{ "entries": [{ "englishTerm": "Shirriff", "polishTerm": "Szeryf" }, null] }""")]
    [InlineData("""{ "entries": [{ "englishTerm": "Shirriff", "polishTerm": "Szeryf", "otherPolishForms": ["Szeryfka", null] }] }""")]
    public async Task Import_ANullBesideAGoodValue_ShouldReturn400(string json)
    {
        // Arrange
        using StringContent body = new(json, Encoding.UTF8, "application/json");

        // Act
        HttpResponseMessage response = await _factory.AdminClient().PostAsync(GlossaryCalls.ImportRoute, body);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await GlossaryCalls.ReadErrorCodeAsync(response)).ShouldBe("Glossary.Validation");
    }

    [Fact]
    public async Task Import_WithManyNullForms_ShouldNameTheProblemOnce()
    {
        // Arrange
        CreateGlossaryEntryRequest entry = new("Shirriff", "Szeryf", OtherPolishForms: new string[500]);

        // Act
        HttpResponseMessage response = await _factory.AdminClient().PostAsJsonAsync(
            GlossaryCalls.ImportRoute, new ImportGlossaryEntriesRequest([entry, entry]));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await GlossaryCalls.ReadDetailAsync(response)).ShouldBe("No entry and no Polish form can be null.");
    }

    [Fact]
    public async Task Import_ALongListOfNulls_ShouldNameOnlyTheLimit()
    {
        // Act
        HttpResponseMessage response = await _factory.AdminClient().PostAsJsonAsync(
            GlossaryCalls.ImportRoute,
            new ImportGlossaryEntriesRequest(new CreateGlossaryEntryRequest[ImportGlossaryEntriesRequest.MaxEntries + 1]));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await GlossaryCalls.ReadDetailAsync(response)).ShouldBe("One import can hold at most 1000 entries.");
    }

    [Theory]
    [InlineData(ImportGlossaryEntriesRequest.MaxEntries, HttpStatusCode.OK)]
    [InlineData(ImportGlossaryEntriesRequest.MaxEntries + 1, HttpStatusCode.BadRequest)]
    public async Task Import_AtTheLimit_ShouldTakeTheLimitAndRefuseOneMore(int count, HttpStatusCode expected)
    {
        // Arrange
        ImportGlossaryEntriesRequest request = new(
            [.. Enumerable.Range(0, count).Select(number => new CreateGlossaryEntryRequest($"Term {number}", "termin"))]);

        // Act
        HttpResponseMessage response = await _factory.AdminClient().PostAsJsonAsync(GlossaryCalls.ImportRoute, request);

        // Assert
        response.StatusCode.ShouldBe(expected);
    }

    [Fact]
    public async Task Import_APairThatWasRemoved_ShouldAddItAgain()
    {
        // Arrange
        using HttpClient client = _factory.AdminClient();
        GlossaryEntryResponse removed = await client.AddTermAsync("Shirriff", "Szeryf");
        await client.DeleteAsync(GlossaryCalls.RouteOf(removed.Id));

        // Act
        ImportGlossaryEntriesResponse response =
            await ImportAsync(client, new ImportGlossaryEntriesRequest([new CreateGlossaryEntryRequest("Shirriff", "Szeryf")]));

        // Assert
        response.ShouldBe(new ImportGlossaryEntriesResponse(Added: 1, AlreadyPresent: 0));
        (await client.GetTermsAsync()).Items.ShouldHaveSingleItem().Id.ShouldNotBe(removed.Id);
    }

    [Fact]
    public async Task Import_WhenTheSameFileLandsAfterThePairsWereRead_ShouldSucceedAndAddNothing()
    {
        // Arrange: the two clicks of a double click both read the pairs before either of them saves.
        using HttpClient firstClick = _factory.AdminClient();
        ImportGlossaryEntriesRequest request = new(
        [
            new CreateGlossaryEntryRequest("Shirriff", "Szeryf"),
            new CreateGlossaryEntryRequest("Bounder", "Pogranicznik")
        ]);
        OtherWriteBeforeTheRowIsSaved interceptor = new(
            AddsEntries, cancellationToken => firstClick.PostAsJsonAsync(GlossaryCalls.ImportRoute, request, cancellationToken));
        await using WebApplicationFactory<Program> host = _factory.WithWriteContextInterceptor(interceptor);

        // Act
        HttpResponseMessage response = await host.AdminClient().PostAsJsonAsync(GlossaryCalls.ImportRoute, request);

        // Assert
        interceptor.Ran.ShouldBeTrue();
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<ImportGlossaryEntriesResponse>(GlossaryCalls.JsonOptions))
            .ShouldBe(new ImportGlossaryEntriesResponse(Added: 0, AlreadyPresent: 2));
        (await firstClick.GetTermsAsync()).TotalCount.ShouldBe(2);
        (await firstClick.GetChangesAsync()).TotalCount.ShouldBe(2);
    }

    [Fact]
    public async Task Import_WhenSomeoneAddsOneOfItsPairsAfterThePairsWereRead_ShouldAddTheOtherOnes()
    {
        // Arrange
        using HttpClient reviewer = _factory.ReviewerClient();
        OtherWriteBeforeTheRowIsSaved interceptor = new(AddsEntries, _ => reviewer.AddTermAsync("Shirriff", "Szeryf"));
        await using WebApplicationFactory<Program> host = _factory.WithWriteContextInterceptor(interceptor);

        // Act
        HttpResponseMessage response = await host.AdminClient().PostAsJsonAsync(
            GlossaryCalls.ImportRoute,
            new ImportGlossaryEntriesRequest(
            [
                new CreateGlossaryEntryRequest("Shirriff", "Szeryf"),
                new CreateGlossaryEntryRequest("Bounder", "Pogranicznik")
            ]));

        // Assert
        interceptor.Ran.ShouldBeTrue();
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<ImportGlossaryEntriesResponse>(GlossaryCalls.JsonOptions))
            .ShouldBe(new ImportGlossaryEntriesResponse(Added: 1, AlreadyPresent: 1));
        (await reviewer.GetTermsAsync()).TotalCount.ShouldBe(2);
        (await reviewer.GetChangesAsync()).TotalCount.ShouldBe(2);
    }

    public ImportGlossaryEntriesTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    private static bool AddsEntries(DbContext context) =>
        context.ChangeTracker.Entries<GlossaryEntry>().Any(entry => entry.State == EntityState.Added);

    private static List<CreateGlossaryEntryRequest> ReadLoadFile() =>
        JsonSerializer.Deserialize<List<CreateGlossaryEntryRequest>>(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "wiki-terms.json")), GlossaryCalls.JsonOptions)!;

    private static string Describe(
        string englishTerm, string polishTerm, string? note, IReadOnlyList<string> otherPolishForms, bool warnsWhenMissing) =>
        $"{englishTerm} | {polishTerm} | {note} | {string.Join(" / ", otherPolishForms)} | {warnsWhenMissing}";

    private static async Task<ImportGlossaryEntriesResponse> ImportAsync(HttpClient client, ImportGlossaryEntriesRequest request)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(GlossaryCalls.ImportRoute, request);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ImportGlossaryEntriesResponse>())!;
    }
}
