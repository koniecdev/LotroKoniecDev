using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Glossary;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Glossary;

[Collection("TranslationApi")]
public sealed class CreateGlossaryEntryTests : IAsyncLifetime
{
    private readonly TranslationSystemApiFactory _factory;

    public Task InitializeAsync() => _factory.ResetDatabaseAsync(GlossaryCalls.TruncateSql);

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Create_AsReviewer_ShouldReturn201WithTheCleanedTextAndNoLocation()
    {
        // Act
        HttpResponseMessage response = await _factory.ReviewerClient().PostAsJsonAsync(
            GlossaryCalls.Route,
            new CreateGlossaryEntryRequest(
                " Order  of the Eye ", "Zakon\nOka", "nazwa frakcji", ["Zakonu Oka", " Zakonu  Oka "], WarnsWhenMissing: false));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        response.Headers.Location.ShouldBeNull();
        GlossaryEntryResponse? body =
            await response.Content.ReadFromJsonAsync<GlossaryEntryResponse>(GlossaryCalls.JsonOptions);
        body.ShouldNotBeNull();
        body.EnglishTerm.ShouldBe("Order of the Eye");
        body.PolishTerm.ShouldBe("Zakon Oka");
        body.Note.ShouldBe("nazwa frakcji");
        body.OtherPolishForms.ShouldBe(["Zakonu Oka"]);
        body.WarnsWhenMissing.ShouldBeFalse();
    }

    [Fact]
    public async Task Create_WithOnlyTheTwoTerms_ShouldWarnByDefaultAndHaveNoNote()
    {
        // Arrange
        using HttpClient client = _factory.ReviewerClient();

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(
            GlossaryCalls.Route, new { englishTerm = "Shirriff", polishTerm = "Szeryf" });

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        GlossaryEntryResponse entry = (await client.GetTermsAsync()).Items.ShouldHaveSingleItem();
        entry.WarnsWhenMissing.ShouldBeTrue();
        entry.Note.ShouldBeNull();
        entry.OtherPolishForms.ShouldBeEmpty();
    }

    [Fact]
    public async Task Create_ShouldLeaveAHistoryRowWithTheAuthorAndNoTextBefore()
    {
        // Arrange
        using HttpClient client = _factory.ReviewerClient();
        DateTimeOffset start = DateTimeOffset.UtcNow.AddSeconds(-1);

        // Act
        GlossaryEntryResponse entry = await client.AddTermAsync("Shirriff", "Szeryf", "strażnik porządku", ["Szeryfka"]);

        // Assert
        GlossaryChangeResponse change = (await client.GetChangesAsync()).Items.ShouldHaveSingleItem();
        change.Id.ShouldBe(entry.LatestChangeId);
        change.EntryId.ShouldBe(entry.Id);
        change.Kind.ShouldBe(GlossaryChangeKind.Created);
        change.Author.DisplayName.ShouldNotBeNullOrWhiteSpace();
        change.ChangedAt.ShouldBeInRange(start, DateTimeOffset.UtcNow.AddSeconds(1));
        change.Before.ShouldBeNull();
        change.After.ShouldNotBeNull();
        change.After.EnglishTerm.ShouldBe("Shirriff");
        change.After.PolishTerm.ShouldBe("Szeryf");
        change.After.Note.ShouldBe("strażnik porządku");
        change.After.OtherPolishForms.ShouldBe(["Szeryfka"]);
        change.After.WarnsWhenMissing.ShouldBeTrue();
    }

    [Fact]
    public async Task Create_ASecondMeaningOfOneTerm_ShouldKeepBothEntriesWithTheirNotes()
    {
        // Arrange
        using HttpClient client = _factory.ReviewerClient();
        await client.AddTermAsync("Stout-axe", "Krzepki Topór", "lud");

        // Act
        await client.AddTermAsync("Stout-axe", "mocny topór", "broń");

        // Assert
        PaginationResponse<GlossaryEntryResponse> terms = await client.GetTermsAsync();
        terms.Items.Select(term => (term.PolishTerm, term.Note))
            .ShouldBe([("Krzepki Topór", "lud"), ("mocny topór", "broń")], ignoreOrder: true);
    }

    [Theory]
    [InlineData("Order of the Eye", "Zakon Oka")]
    [InlineData("order OF the eye", "Zakon Oka")]
    [InlineData("… Order of the Eye …", "Zakon Oka")]
    [InlineData("... Order of the Eye", "Zakon Oka")]
    [InlineData(@"\qOrder of the Eye\q", "Zakon Oka")]
    public async Task Create_APairTheGlossaryHas_ShouldReturn422AndAddNothing(string englishTerm, string polishTerm)
    {
        // Arrange
        using HttpClient client = _factory.ReviewerClient();
        await client.AddTermAsync("Order of the Eye", "Zakon Oka");

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(
            GlossaryCalls.Route, new CreateGlossaryEntryRequest(englishTerm, polishTerm));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await GlossaryCalls.ReadErrorCodeAsync(response)).ShouldBe("GlossaryEntry.AlreadyExists");
        (await client.GetTermsAsync()).TotalCount.ShouldBe(1);
        (await client.GetChangesAsync()).TotalCount.ShouldBe(1);
    }

    [Fact]
    public async Task Create_ThePolishInAnotherLetterCase_ShouldAddIt()
    {
        // Arrange
        using HttpClient client = _factory.ReviewerClient();
        await client.AddTermAsync("Order of the Eye", "Zakon Oka");

        // Act
        await client.AddTermAsync("Order of the Eye", "zakon oka");

        // Assert
        (await client.GetTermsAsync()).TotalCount.ShouldBe(2);
    }

    [Fact]
    public async Task Create_APairThatWasRemoved_ShouldAddItAgain()
    {
        // Arrange
        using HttpClient client = _factory.ReviewerClient();
        GlossaryEntryResponse removed = await client.AddTermAsync("Shirriff", "Szeryf");
        (await client.DeleteAsync(GlossaryCalls.RouteOf(removed.Id))).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // Act
        GlossaryEntryResponse added = await client.AddTermAsync("Shirriff", "Szeryf");

        // Assert
        added.Id.ShouldNotBe(removed.Id);
        (await client.GetTermsAsync()).Items.ShouldHaveSingleItem().Id.ShouldBe(added.Id);
    }

    [Fact]
    public async Task Create_TheSamePairManyTimesAtOnce_ShouldKeepOneAndRefuseTheRestCleanly()
    {
        // Arrange
        using HttpClient client = _factory.ReviewerClient();

        // Act
        HttpResponseMessage[] responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            client.PostAsJsonAsync(GlossaryCalls.Route, new CreateGlossaryEntryRequest("Shirriff", "Szeryf"))));

        // Assert
        responses.Count(response => response.StatusCode is HttpStatusCode.Created).ShouldBe(1);
        responses.Where(response => response.StatusCode is not HttpStatusCode.Created)
            .ShouldAllBe(response => response.StatusCode == HttpStatusCode.UnprocessableEntity
                                     || response.StatusCode == HttpStatusCode.Conflict);
        (await Task.WhenAll(responses.Where(response => response.StatusCode is not HttpStatusCode.Created)
                .Select(GlossaryCalls.ReadErrorCodeAsync)))
            .ShouldAllBe(code => code == "GlossaryEntry.AlreadyExists");
        (await client.GetTermsAsync()).TotalCount.ShouldBe(1);
        (await client.GetChangesAsync()).TotalCount.ShouldBe(1);
    }

    [Theory]
    [InlineData("", "Szeryf", "GlossaryEntry.EnglishTerm.NullOrEmpty")]
    [InlineData("…", "Szeryf", "GlossaryEntry.EnglishTerm.NoLetterOrDigit")]
    [InlineData("Shirriff", " ", "GlossaryEntry.PolishTerm.NullOrEmpty")]
    [InlineData("Shirriff", "-", "GlossaryEntry.PolishTerm.NoLetterOrDigit")]
    public async Task Create_WithATermThatCannotBeUsed_ShouldReturn400WithItsCode(
        string englishTerm, string polishTerm, string expectedCode)
    {
        // Act
        HttpResponseMessage response = await _factory.ReviewerClient().PostAsJsonAsync(
            GlossaryCalls.Route, new CreateGlossaryEntryRequest(englishTerm, polishTerm));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await GlossaryCalls.ReadErrorCodeAsync(response)).ShouldBe(expectedCode);
    }

    [Fact]
    public async Task Create_WithManyNullForms_ShouldNameTheProblemOnce()
    {
        // Act: a problem for each element would let a small request grow into a huge answer.
        HttpResponseMessage response = await _factory.ReviewerClient().PostAsJsonAsync(
            GlossaryCalls.Route, new CreateGlossaryEntryRequest("Shirriff", "Szeryf", OtherPolishForms: new string[500]));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await GlossaryCalls.ReadDetailAsync(response)).ShouldBe("A Polish form cannot be null.");
    }

    [Theory]
    [InlineData("""{ "polishTerm": "Szeryf" }""", "GlossaryEntry.EnglishTerm.NullOrEmpty")]
    [InlineData("""{ "englishTerm": "Shirriff" }""", "GlossaryEntry.PolishTerm.NullOrEmpty")]
    [InlineData("""{ "englishTerm": "Shirriff", "polishTerm": "Szeryf", "otherPolishForms": [null] }""", "Glossary.Validation")]
    [InlineData("""{ "englishTerm": "Shirriff", "polishTerm": "Szeryf", "otherPolishForms": ["Szeryfka", null] }""", "Glossary.Validation")]
    public async Task Create_WithAMissingValue_ShouldReturn400(string json, string expectedCode)
    {
        // Arrange
        using StringContent body = new(json, System.Text.Encoding.UTF8, "application/json");

        // Act
        HttpResponseMessage response = await _factory.ReviewerClient().PostAsync(GlossaryCalls.Route, body);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await GlossaryCalls.ReadErrorCodeAsync(response)).ShouldBe(expectedCode);
    }

    public CreateGlossaryEntryTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }
}
