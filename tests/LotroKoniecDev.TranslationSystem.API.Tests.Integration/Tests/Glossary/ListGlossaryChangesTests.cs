using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Glossary;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Glossary;

[Collection("TranslationApi")]
public sealed class ListGlossaryChangesTests : IAsyncLifetime
{
    private readonly TranslationSystemApiFactory _factory;
    private GlossaryEntryResponse _shirriff = null!;

    public async Task InitializeAsync()
    {
        await _factory.ResetDatabaseAsync(GlossaryCalls.TruncateSql);

        using HttpClient client = _factory.ReviewerClient();
        _shirriff = await client.AddTermAsync("Shirriff", "Szeryf");
        GlossaryEntryResponse bounder = await client.AddTermAsync("Bounder", "Strażnik Pogranicza");
        await client.PutAsJsonAsync(GlossaryCalls.RouteOf(bounder.Id), bounder.WithPolish("Pogranicznik"));
        await client.DeleteAsync(GlossaryCalls.RouteOf(_shirriff.Id));
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task List_AsTranslator_ShouldReturnEveryChangeNewestFirst()
    {
        // Act
        PaginationResponse<GlossaryChangeResponse> changes = await _factory.TranslatorClient().GetChangesAsync();

        // Assert
        changes.Items.Select(change => (change.Kind, (change.After ?? change.Before)!.EnglishTerm)).ShouldBe(
        [
            (GlossaryChangeKind.Removed, "Shirriff"),
            (GlossaryChangeKind.Changed, "Bounder"),
            (GlossaryChangeKind.Created, "Bounder"),
            (GlossaryChangeKind.Created, "Shirriff"),
        ]);
    }

    [Fact]
    public async Task List_OfOneEntry_ShouldLeaveOutTheOthers()
    {
        // Act
        PaginationResponse<GlossaryChangeResponse> changes =
            await _factory.TranslatorClient().GetChangesAsync($"?entryId={_shirriff.Id.Value}");

        // Assert
        changes.Items.Select(change => change.Kind).ShouldBe([GlossaryChangeKind.Removed, GlossaryChangeKind.Created]);
        changes.TotalCount.ShouldBe(2);
    }

    [Fact]
    public async Task List_TheSecondPage_ShouldGoOnFromTheFirst()
    {
        // Act
        PaginationResponse<GlossaryChangeResponse> changes =
            await _factory.TranslatorClient().GetChangesAsync("?page=2&pageSize=3");

        // Assert
        changes.Items.ShouldHaveSingleItem().Kind.ShouldBe(GlossaryChangeKind.Created);
        changes.TotalCount.ShouldBe(4);
    }

    public ListGlossaryChangesTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }
}
