using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Glossary;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate.Enums;
using Microsoft.AspNetCore.Mvc.Testing;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Glossary;

[Collection("TranslationApi")]
public sealed class UpdateGlossaryEntryTests : IAsyncLifetime
{
    private readonly TranslationSystemApiFactory _factory;

    public Task InitializeAsync() => _factory.ResetDatabaseAsync(GlossaryCalls.TruncateSql);

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Update_WithTheVersionThatCreateReturned_ShouldSaveAndKeepBothTextsInTheHistory()
    {
        // Arrange
        using HttpClient client = _factory.ReviewerClient();
        GlossaryEntryResponse entry = await client.AddTermAsync("Bounder", "Strażnik Pogranicza", "zawód");

        // Act
        HttpResponseMessage response = await client.PutAsJsonAsync(
            GlossaryCalls.RouteOf(entry.Id),
            new UpdateGlossaryEntryRequest(
                "Bounders", "Pogranicznik", Note: null, ["Pograniczniczka"], WarnsWhenMissing: false, entry.Version));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        GlossaryEntryResponse? body =
            await response.Content.ReadFromJsonAsync<GlossaryEntryResponse>(GlossaryCalls.JsonOptions);
        body.ShouldNotBeNull();
        body.Id.ShouldBe(entry.Id);
        body.EnglishTerm.ShouldBe("Bounders");
        body.PolishTerm.ShouldBe("Pogranicznik");
        body.Note.ShouldBeNull();
        body.OtherPolishForms.ShouldBe(["Pograniczniczka"]);
        body.WarnsWhenMissing.ShouldBeFalse();
        body.Version.ShouldBe(2);

        GlossaryChangeResponse change = (await client.GetChangesAsync()).Items.First();
        change.EntryId.ShouldBe(entry.Id);
        change.Kind.ShouldBe(GlossaryChangeKind.Changed);
        change.Before.ShouldNotBeNull();
        change.Before.EnglishTerm.ShouldBe("Bounder");
        change.Before.PolishTerm.ShouldBe("Strażnik Pogranicza");
        change.Before.Note.ShouldBe("zawód");
        change.After.ShouldNotBeNull();
        change.After.PolishTerm.ShouldBe("Pogranicznik");
        change.After.Note.ShouldBeNull();
    }

    [Fact]
    public async Task Update_SentTwice_ShouldSucceedTwiceAndWriteOneHistoryRow()
    {
        // Arrange: the website sends a PUT again when it gets no answer.
        using HttpClient client = _factory.ReviewerClient();
        GlossaryEntryResponse entry = await client.AddTermAsync("Bounder", "Strażnik Pogranicza");
        UpdateGlossaryEntryRequest request = entry.WithPolish("Pogranicznik");

        // Act
        HttpResponseMessage first = await client.PutAsJsonAsync(GlossaryCalls.RouteOf(entry.Id), request);
        HttpResponseMessage second = await client.PutAsJsonAsync(GlossaryCalls.RouteOf(entry.Id), request);

        // Assert
        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        second.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.GetChangesAsync()).Items
            .Count(change => change.Kind is GlossaryChangeKind.Changed)
            .ShouldBe(1);
    }

    [Fact]
    public async Task Update_AfterSomeoneElseChangedTheEntry_ShouldReturn409AndKeepTheirText()
    {
        // Arrange
        using HttpClient client = _factory.ReviewerClient();
        GlossaryEntryResponse seen = await client.AddTermAsync("Bounder", "Strażnik Pogranicza");
        await _factory.AdminClient().PutAsJsonAsync(GlossaryCalls.RouteOf(seen.Id), seen.WithPolish("Pogranicznik"));

        // Act
        HttpResponseMessage response = await client.PutAsJsonAsync(
            GlossaryCalls.RouteOf(seen.Id), seen.WithPolish("Graniczny"));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await GlossaryCalls.ReadErrorCodeAsync(response)).ShouldBe("GlossaryEntry.ChangedMeanwhile");
        (await client.GetTermsAsync()).Items.ShouldHaveSingleItem().PolishTerm.ShouldBe("Pogranicznik");
    }

    [Fact]
    public async Task Update_SentAgainAfterSomeonePutTheOldTextBack_ShouldReturn409AndKeepTheUndo()
    {
        // Arrange: the answer to the first PUT got lost, and somebody undid that change before the resend.
        using HttpClient client = _factory.ReviewerClient();
        GlossaryEntryResponse seen = await client.AddTermAsync("Bounder", "Strażnik Pogranicza");
        UpdateGlossaryEntryRequest request = seen.WithPolish("Pogranicznik");
        await client.PutAsJsonAsync(GlossaryCalls.RouteOf(seen.Id), request);
        GlossaryEntryResponse changed = (await client.GetTermsAsync()).Items.ShouldHaveSingleItem();
        HttpResponseMessage undo = await _factory.AdminClient().PutAsJsonAsync(
            GlossaryCalls.RouteOf(seen.Id), changed.WithPolish("Strażnik Pogranicza"));
        undo.StatusCode.ShouldBe(HttpStatusCode.OK);

        // Act
        HttpResponseMessage resent = await client.PutAsJsonAsync(GlossaryCalls.RouteOf(seen.Id), request);

        // Assert
        resent.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await GlossaryCalls.ReadErrorCodeAsync(resent)).ShouldBe("GlossaryEntry.ChangedMeanwhile");
        (await client.GetTermsAsync()).Items.ShouldHaveSingleItem().PolishTerm.ShouldBe("Strażnik Pogranicza");
        (await client.GetChangesAsync()).TotalCount.ShouldBe(3);
    }

    [Fact]
    public async Task Update_WhenTheSameChangeLandsAfterTheEntryWasRead_ShouldSucceedAndWriteOneHistoryRow()
    {
        // Arrange: the two clicks of a double click both read the entry before either of them saves.
        using HttpClient firstClick = _factory.ReviewerClient();
        GlossaryEntryResponse entry = await firstClick.AddTermAsync("Bounder", "Strażnik Pogranicza");
        UpdateGlossaryEntryRequest request = entry.WithPolish("Pogranicznik");
        OtherWriteBeforeTheRowIsSaved interceptor = new(
            entry.Id, cancellationToken => firstClick.PutAsJsonAsync(GlossaryCalls.RouteOf(entry.Id), request, cancellationToken));
        await using WebApplicationFactory<Program> host = _factory.WithWriteContextInterceptor(interceptor);
        using HttpClient secondClick = host.ReviewerClient();

        // Act
        HttpResponseMessage response = await secondClick.PutAsJsonAsync(GlossaryCalls.RouteOf(entry.Id), request);

        // Assert
        interceptor.Ran.ShouldBeTrue();
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        GlossaryEntryResponse? body =
            await response.Content.ReadFromJsonAsync<GlossaryEntryResponse>(GlossaryCalls.JsonOptions);
        body.ShouldNotBeNull().Version.ShouldBe(2);
        body.PolishTerm.ShouldBe("Pogranicznik");
        (await firstClick.GetChangesAsync()).Items.Select(change => change.Kind)
            .ShouldBe([GlossaryChangeKind.Changed, GlossaryChangeKind.Created]);
    }

    [Fact]
    public async Task Update_WhenAnotherTextLandsAfterTheEntryWasRead_ShouldReturn409ChangedMeanwhileAndKeepThatText()
    {
        // Arrange
        using HttpClient client = _factory.ReviewerClient();
        GlossaryEntryResponse entry = await client.AddTermAsync("Bounder", "Strażnik Pogranicza");
        OtherWriteBeforeTheRowIsSaved interceptor = new(
            entry.Id,
            cancellationToken => client.PutAsJsonAsync(
                GlossaryCalls.RouteOf(entry.Id), entry.WithPolish("Pogranicznik"), cancellationToken));
        await using WebApplicationFactory<Program> host = _factory.WithWriteContextInterceptor(interceptor);

        // Act
        HttpResponseMessage response = await host.ReviewerClient().PutAsJsonAsync(
            GlossaryCalls.RouteOf(entry.Id), entry.WithPolish("Graniczny"));

        // Assert: this code, unlike the general one, gets the page's link that opens the term again.
        interceptor.Ran.ShouldBeTrue();
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await GlossaryCalls.ReadErrorCodeAsync(response)).ShouldBe("GlossaryEntry.ChangedMeanwhile");
        (await client.GetTermsAsync()).Items.ShouldHaveSingleItem().PolishTerm.ShouldBe("Pogranicznik");
        (await client.GetChangesAsync()).TotalCount.ShouldBe(2);
    }

    [Fact]
    public async Task Update_WhenARemovalLandsAfterTheEntryWasRead_ShouldReturn404AndKeepItRemoved()
    {
        // Arrange
        using HttpClient client = _factory.ReviewerClient();
        GlossaryEntryResponse entry = await client.AddTermAsync("Bounder", "Strażnik Pogranicza");
        OtherWriteBeforeTheRowIsSaved interceptor = new(
            entry.Id, cancellationToken => client.DeleteAsync(GlossaryCalls.RouteOf(entry.Id), cancellationToken));
        await using WebApplicationFactory<Program> host = _factory.WithWriteContextInterceptor(interceptor);

        // Act
        HttpResponseMessage response = await host.ReviewerClient().PutAsJsonAsync(
            GlossaryCalls.RouteOf(entry.Id), entry.WithPolish("Pogranicznik"));

        // Assert
        interceptor.Ran.ShouldBeTrue();
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await GlossaryCalls.ReadErrorCodeAsync(response)).ShouldBe("GlossaryEntry.NotFound");
        (await client.GetTermsAsync()).Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task Update_WhenAnotherEntryTakesThePairAfterTheCheck_ShouldReturn409AlreadyExistsAndChangeNothing()
    {
        // Arrange: the check finds no such pair, so only the unique index can refuse the save.
        using HttpClient client = _factory.ReviewerClient();
        GlossaryEntryResponse entry = await client.AddTermAsync("Bounder", "Strażnik Pogranicza");
        OtherWriteBeforeTheRowIsSaved interceptor = new(entry.Id, _ => client.AddTermAsync("Bounder", "Pogranicznik"));
        await using WebApplicationFactory<Program> host = _factory.WithWriteContextInterceptor(interceptor);

        // Act
        HttpResponseMessage response = await host.ReviewerClient().PutAsJsonAsync(
            GlossaryCalls.RouteOf(entry.Id), entry.WithPolish("Pogranicznik"));

        // Assert
        interceptor.Ran.ShouldBeTrue();
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await GlossaryCalls.ReadErrorCodeAsync(response)).ShouldBe("GlossaryEntry.AlreadyExists");
        (await client.GetTermsAsync()).Items.Select(term => term.PolishTerm)
            .ShouldBe(["Strażnik Pogranicza", "Pogranicznik"], ignoreOrder: true);
        (await client.GetChangesAsync()).TotalCount.ShouldBe(2);
    }

    [Fact]
    public async Task Update_ManyDifferentTextsAtOnceFromOneForm_ShouldKeepOneAndRefuseTheRest()
    {
        // Arrange
        using HttpClient client = _factory.ReviewerClient();
        GlossaryEntryResponse entry = await client.AddTermAsync("Bounder", "Strażnik Pogranicza");

        // Act
        HttpResponseMessage[] responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(number =>
            client.PutAsJsonAsync(GlossaryCalls.RouteOf(entry.Id), entry.WithPolish($"Pogranicznik {number}"))));

        // Assert
        responses.Count(response => response.StatusCode is HttpStatusCode.OK).ShouldBe(1);
        responses.Count(response => response.StatusCode is HttpStatusCode.Conflict).ShouldBe(7);
        (await client.GetChangesAsync()).TotalCount.ShouldBe(2);
    }

    [Fact]
    public async Task Update_ToAPairAnotherEntryHas_ShouldReturn422AndChangeNothing()
    {
        // Arrange
        using HttpClient client = _factory.ReviewerClient();
        await client.AddTermAsync("Stout-axe", "Krzepki Topór");
        GlossaryEntryResponse entry = await client.AddTermAsync("Stout-axe", "mocny topór");

        // Act
        HttpResponseMessage response = await client.PutAsJsonAsync(
            GlossaryCalls.RouteOf(entry.Id), entry.WithPolish("Krzepki Topór"));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await GlossaryCalls.ReadErrorCodeAsync(response)).ShouldBe("GlossaryEntry.AlreadyExists");
        PaginationResponse<GlossaryEntryResponse> terms = await client.GetTermsAsync();
        terms.Items.Select(term => term.PolishTerm).ShouldBe(["Krzepki Topór", "mocny topór"], ignoreOrder: true);
        (await client.GetChangesAsync()).TotalCount.ShouldBe(2);
    }

    [Fact]
    public async Task Update_OnlyTheNote_ShouldNotCountTheEntryAsItsOwnDuplicate()
    {
        // Arrange
        using HttpClient client = _factory.ReviewerClient();
        GlossaryEntryResponse entry = await client.AddTermAsync("Shirriff", "Szeryf");

        // Act
        HttpResponseMessage response = await client.PutAsJsonAsync(
            GlossaryCalls.RouteOf(entry.Id),
            new UpdateGlossaryEntryRequest("Shirriff", "Szeryf", "strażnik porządku", [], WarnsWhenMissing: true, entry.Version));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.GetTermsAsync()).Items.ShouldHaveSingleItem().Note.ShouldBe("strażnik porządku");
    }

    [Fact]
    public async Task Update_ARemovedEntry_ShouldReturn404()
    {
        // Arrange
        using HttpClient client = _factory.ReviewerClient();
        GlossaryEntryResponse entry = await client.AddTermAsync("Shirriff", "Szeryf");
        await client.DeleteAsync(GlossaryCalls.RouteOf(entry.Id));

        // Act
        HttpResponseMessage response = await client.PutAsJsonAsync(
            GlossaryCalls.RouteOf(entry.Id), entry.WithPolish("Szeryf Shire"));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await GlossaryCalls.ReadErrorCodeAsync(response)).ShouldBe("GlossaryEntry.NotFound");
    }

    [Fact]
    public async Task Update_AnUnknownEntry_ShouldReturn404()
    {
        // Act
        HttpResponseMessage response = await _factory.ReviewerClient().PutAsJsonAsync(
            GlossaryCalls.RouteOf(GlossaryEntryId.Create()),
            new UpdateGlossaryEntryRequest("Shirriff", "Szeryf", null, null, WarnsWhenMissing: true, Version: 1));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Update_WithNoVersion_ShouldReturn400()
    {
        // Arrange
        using HttpClient client = _factory.ReviewerClient();
        GlossaryEntryResponse entry = await client.AddTermAsync("Shirriff", "Szeryf");

        // Act
        HttpResponseMessage response = await client.PutAsJsonAsync(
            GlossaryCalls.RouteOf(entry.Id), new { englishTerm = "Shirriff", polishTerm = "Szeryf Shire", warnsWhenMissing = true });

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await GlossaryCalls.ReadErrorCodeAsync(response)).ShouldBe("Glossary.Validation");
    }

    [Theory]
    [InlineData("…", "Szeryf", "GlossaryEntry.EnglishTerm.NoLetterOrDigit")]
    [InlineData("Shirriff", " ", "GlossaryEntry.PolishTerm.NullOrEmpty")]
    public async Task Update_ToATermThatCannotBeUsed_ShouldReturn400WithItsCodeAndChangeNothing(
        string englishTerm, string polishTerm, string expectedCode)
    {
        // Arrange
        using HttpClient client = _factory.ReviewerClient();
        GlossaryEntryResponse entry = await client.AddTermAsync("Bounder", "Pogranicznik");

        // Act
        HttpResponseMessage response = await client.PutAsJsonAsync(
            GlossaryCalls.RouteOf(entry.Id),
            new UpdateGlossaryEntryRequest(englishTerm, polishTerm, null, [], WarnsWhenMissing: true, entry.Version));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await GlossaryCalls.ReadErrorCodeAsync(response)).ShouldBe(expectedCode);
        (await client.GetTermsAsync()).Items.ShouldHaveSingleItem().PolishTerm.ShouldBe("Pogranicznik");
    }

    [Fact]
    public async Task Update_WithManyNullForms_ShouldNameTheProblemOnce()
    {
        // Arrange
        using HttpClient client = _factory.ReviewerClient();
        GlossaryEntryResponse entry = await client.AddTermAsync("Shirriff", "Szeryf");
        string[] forms = ["Szeryfka", .. new string[500]];

        // Act
        HttpResponseMessage response = await client.PutAsJsonAsync(
            GlossaryCalls.RouteOf(entry.Id),
            new UpdateGlossaryEntryRequest("Shirriff", "Szeryf", null, forms, WarnsWhenMissing: true, entry.Version));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await GlossaryCalls.ReadErrorCodeAsync(response)).ShouldBe("Glossary.Validation");
        (await GlossaryCalls.ReadDetailAsync(response)).ShouldBe("A Polish form cannot be null.");
    }

    [Fact]
    public async Task Update_WithAnEmptyId_ShouldReturn400()
    {
        // Act
        HttpResponseMessage response = await _factory.ReviewerClient().PutAsJsonAsync(
            GlossaryCalls.RouteOf(GlossaryEntryId.Empty),
            new UpdateGlossaryEntryRequest("Shirriff", "Szeryf", null, [], WarnsWhenMissing: true, Version: 1));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await GlossaryCalls.ReadErrorCodeAsync(response)).ShouldBe("Glossary.Validation");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Update_OnlyTheWarning_ShouldKeepBothSwitchesInTheHistory(bool warnedBefore)
    {
        // Arrange
        using HttpClient client = _factory.ReviewerClient();
        GlossaryEntryResponse entry = await client.AddTermAsync("Friend", "Znajomy", warnsWhenMissing: warnedBefore);

        // Act
        HttpResponseMessage response = await client.PutAsJsonAsync(
            GlossaryCalls.RouteOf(entry.Id),
            new UpdateGlossaryEntryRequest("Friend", "Znajomy", null, [], WarnsWhenMissing: !warnedBefore, entry.Version));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        GlossaryChangeResponse change = (await client.GetChangesAsync()).Items.First();
        change.Before.ShouldNotBeNull().WarnsWhenMissing.ShouldBe(warnedBefore);
        change.After.ShouldNotBeNull().WarnsWhenMissing.ShouldBe(!warnedBefore);
    }

    public UpdateGlossaryEntryTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }
}
