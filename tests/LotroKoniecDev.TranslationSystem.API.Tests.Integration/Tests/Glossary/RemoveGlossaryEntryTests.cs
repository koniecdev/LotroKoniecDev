using LotroKoniecDev.TranslationSystem.Contracts.Glossary;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Glossary;

[Collection("TranslationApi")]
public sealed class RemoveGlossaryEntryTests : IAsyncLifetime
{
    private readonly TranslationSystemApiFactory _factory;

    public Task InitializeAsync() => _factory.ResetDatabaseAsync(GlossaryCalls.TruncateSql);

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Remove_AnEntry_ShouldHideItFromTheListAndTheSearchButNotFromTheHistory()
    {
        // Arrange
        using HttpClient client = _factory.ReviewerClient();
        GlossaryEntryResponse entry = await client.AddTermAsync("Shirriff", "Szeryf", "strażnik porządku");

        // Act
        HttpResponseMessage response = await client.DeleteAsync(GlossaryCalls.RouteOf(entry.Id));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.GetTermsAsync()).Items.ShouldBeEmpty();
        (await client.GetTermsAsync("?search=Shirriff")).Items.ShouldBeEmpty();

        GlossaryChangeResponse removal = (await client.GetChangesAsync($"?entryId={entry.Id.Value}")).Items.First();
        removal.Kind.ShouldBe(GlossaryChangeKind.Removed);
        removal.Before.ShouldNotBeNull();
        removal.Before.PolishTerm.ShouldBe("Szeryf");
        removal.Before.Note.ShouldBe("strażnik porządku");
        removal.After.ShouldBeNull();
    }

    [Fact]
    public async Task Remove_Twice_ShouldSucceedTwiceAndWriteOneHistoryRow()
    {
        // Arrange
        using HttpClient client = _factory.ReviewerClient();
        GlossaryEntryResponse entry = await client.AddTermAsync("Shirriff", "Szeryf");
        await client.DeleteAsync(GlossaryCalls.RouteOf(entry.Id));

        // Act
        HttpResponseMessage response = await client.DeleteAsync(GlossaryCalls.RouteOf(entry.Id));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.GetChangesAsync()).TotalCount.ShouldBe(2);
    }

    [Fact]
    public async Task Remove_AnUnknownEntry_ShouldReturn404()
    {
        // Act
        HttpResponseMessage response =
            await _factory.ReviewerClient().DeleteAsync(GlossaryCalls.RouteOf(GlossaryEntryId.Create()));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Remove_WithAnEmptyId_ShouldReturn400()
    {
        // Act
        HttpResponseMessage response =
            await _factory.ReviewerClient().DeleteAsync(GlossaryCalls.RouteOf(GlossaryEntryId.Empty));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await GlossaryCalls.ReadErrorCodeAsync(response)).ShouldBe("Glossary.Validation");
    }

    public RemoveGlossaryEntryTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }
}
