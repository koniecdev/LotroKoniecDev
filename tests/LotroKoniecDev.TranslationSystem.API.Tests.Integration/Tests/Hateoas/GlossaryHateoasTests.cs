using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Discovery;
using LotroKoniecDev.TranslationSystem.Contracts.Glossary;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Hateoas;

/// <summary>
/// The links follow the caller's rights (ADR-0040): a plain translator gets no link to a write.
/// </summary>
[Collection("TranslationApi")]
public sealed class GlossaryHateoasTests : IAsyncLifetime
{
    private readonly TranslationSystemApiFactory _factory;
    private GlossaryEntryResponse _entry = null!;

    public async Task InitializeAsync()
    {
        await _factory.ResetDatabaseAsync(GlossaryCalls.TruncateSql);
        _entry = await _factory.ReviewerClient().AddTermAsync("Shirriff", "Szeryf");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Discovery_AsATranslator_ShouldOfferTheGlossary()
    {
        // Act
        DiscoveryResponse discovery = await _factory.TranslatorClient().GetWithLinksAsync<DiscoveryResponse>("/");

        // Assert
        LinkDto link = discovery.Links.Where(link => link.Rel == Rels.Glossary).ShouldHaveSingleItem();
        new Uri(link.Href).AbsolutePath.ShouldBe(GlossaryCalls.Route);
    }

    [Fact]
    public async Task Discovery_WithoutAToken_ShouldNotOfferTheGlossary()
    {
        // Act
        DiscoveryResponse discovery = await _factory.CreateClient().GetWithLinksAsync<DiscoveryResponse>("/");

        // Assert
        discovery.Links.ShouldNotContain(link => link.Rel == Rels.Glossary);
    }

    [Fact]
    public async Task List_AsATranslator_ShouldOfferOnlyTheHistory()
    {
        // Act
        PaginationResponse<GlossaryEntryResponse> terms = await GetListAsync(_factory.TranslatorClient());

        // Assert
        terms.Links.Select(link => link.Rel).ShouldBe([Rels.Self, Rels.History], ignoreOrder: true);
        terms.Items.ShouldHaveSingleItem().Links.Select(link => link.Rel).ShouldBe([Rels.History]);
    }

    [Fact]
    public async Task List_AsAReviewer_ShouldOfferTheChangesButNotTheImport()
    {
        // Act
        PaginationResponse<GlossaryEntryResponse> terms = await GetListAsync(_factory.ReviewerClient());

        // Assert
        terms.Links.Select(link => link.Rel).ShouldBe([Rels.Self, Rels.History, Rels.Create], ignoreOrder: true);
        terms.Items.ShouldHaveSingleItem().Links.Select(link => (link.Rel, link.Method)).ShouldBe(
            [(Rels.History, "GET"), (Rels.Update, "PUT"), (Rels.Delete, "DELETE")], ignoreOrder: true);
    }

    [Fact]
    public async Task List_AsTheAdmin_ShouldOfferTheImportToo()
    {
        // Act
        PaginationResponse<GlossaryEntryResponse> terms = await GetListAsync(_factory.AdminClient());

        // Assert
        terms.Links.Select(link => link.Rel)
            .ShouldBe([Rels.Self, Rels.History, Rels.Create, Rels.Import], ignoreOrder: true);
    }

    [Fact]
    public async Task HistoryLinkOfAnEntry_ShouldLeadToItsOwnChanges()
    {
        // Arrange
        using HttpClient client = _factory.ReviewerClient();
        await client.AddTermAsync("Bounder", "Pogranicznik");
        PaginationResponse<GlossaryEntryResponse> terms = await GetListAsync(client);
        string href = terms.Items.Single(term => term.Id == _entry.Id).Links.Single(link => link.Rel == Rels.History).Href;

        // Act
        PaginationResponse<GlossaryChangeResponse> changes =
            await client.GetWithLinksAsync<PaginationResponse<GlossaryChangeResponse>>(href);

        // Assert
        changes.Items.ShouldHaveSingleItem().EntryId.ShouldBe(_entry.Id);
    }

    [Fact]
    public async Task PageLinksOfTheHistory_ShouldKeepTheEntry()
    {
        // Arrange
        using HttpClient client = _factory.ReviewerClient();
        await client.PutAsJsonAsync(GlossaryCalls.RouteOf(_entry.Id), _entry.WithPolish("Szeryf Shire"));

        // Act
        PaginationResponse<GlossaryChangeResponse> changes =
            await client.GetWithLinksAsync<PaginationResponse<GlossaryChangeResponse>>(
                $"{GlossaryCalls.ChangesRoute}?entryId={_entry.Id.Value}&pageSize=1");

        // Assert
        string next = changes.Links.Single(link => link.Rel == Rels.NextPage).Href;
        next.ShouldContain($"entryId={_entry.Id.Value}");
        next.ShouldContain("page=2");
    }

    public GlossaryHateoasTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    private static Task<PaginationResponse<GlossaryEntryResponse>> GetListAsync(HttpClient client) =>
        client.GetWithLinksAsync<PaginationResponse<GlossaryEntryResponse>>(GlossaryCalls.Route);
}
