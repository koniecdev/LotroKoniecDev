using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Glossary;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Glossary;

[Collection("TranslationApi")]
public sealed class ListGlossaryEntriesTests : IAsyncLifetime
{
    private readonly TranslationSystemApiFactory _factory;

    public async Task InitializeAsync()
    {
        await _factory.ResetDatabaseAsync(GlossaryCalls.TruncateSql);

        using HttpClient client = _factory.ReviewerClient();
        await client.AddTermAsync("shirriff", "Szeryf", "strażnik porządku w Shire");
        await client.AddTermAsync("Auctioneer", "Licytator", note: null, ["Licytatorka"]);
        await client.AddTermAsync("100% Morale", "pełne morale");
        await client.AddTermAsync("Bounder", "Pogranicznik");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task List_AsTranslator_ShouldReturnTheTermsInAlphabeticalOrderIgnoringLetterCase()
    {
        // Act
        PaginationResponse<GlossaryEntryResponse> terms = await _factory.TranslatorClient().GetTermsAsync();

        // Assert
        terms.Items.Select(term => term.EnglishTerm)
            .ShouldBe(["100% Morale", "Auctioneer", "Bounder", "shirriff"]);
        terms.TotalCount.ShouldBe(4);
        terms.PageSize.ShouldBe(ListGlossaryEntriesRequest.DefaultPageSize);
    }

    [Theory]
    [InlineData("SHIRR", "shirriff")]
    [InlineData("pogranicz", "Bounder")]
    [InlineData("licytatorka", "Auctioneer")]
    [InlineData("porządku", "shirriff")]
    [InlineData("%", "100% Morale")]
    [InlineData(" bounder ", "Bounder")]
    [InlineData("shirr\0iff", "shirriff")]
    [InlineData("bounder \0", "Bounder")]
    public async Task List_WithASearch_ShouldLookInEveryTextOfAnEntry(string search, string expectedTerm)
    {
        // Act
        PaginationResponse<GlossaryEntryResponse> terms =
            await _factory.TranslatorClient().GetTermsAsync($"?search={Uri.EscapeDataString(search)}");

        // Assert
        terms.Items.ShouldHaveSingleItem().EnglishTerm.ShouldBe(expectedTerm);
        terms.TotalCount.ShouldBe(1);
    }

    [Fact]
    public async Task List_WithASearchOfOnlyANul_ShouldReturnEveryTermAsWithNoSearch()
    {
        // Act: PostgreSQL refuses a NUL in any text (#1516).
        PaginationResponse<GlossaryEntryResponse> terms = await _factory.TranslatorClient().GetTermsAsync("?search=%00");

        // Assert
        terms.TotalCount.ShouldBe(4);
    }

    [Theory]
    [InlineData("Hunter's Lodge", "Hunter’s Lodge")]
    [InlineData("Hunter’s Lodge", "hunter's")]
    [InlineData("… Trainer", "... Trainer")]
    [InlineData("... Trainer", "… trainer")]
    [InlineData("Stock_% …", "Stock_% ...")]
    public async Task List_WithTheEnglishTypedWithOtherSigns_ShouldFindTheTerm(string term, string search)
    {
        // Arrange: the add form calls these two spellings one term, so the search must too.
        await _factory.ReviewerClient().AddTermAsync(term, "termin");

        // Act
        PaginationResponse<GlossaryEntryResponse> terms =
            await _factory.TranslatorClient().GetTermsAsync($"?search={Uri.EscapeDataString(search)}");

        // Assert
        terms.Items.ShouldHaveSingleItem().EnglishTerm.ShouldBe(term);
    }

    [Fact]
    public async Task List_WithASearchForOnlyThePatternSign_ShouldFindThePatternsAndNotEveryTerm()
    {
        // Arrange
        await _factory.ReviewerClient().AddTermAsync("… Trainer", "Trener …");

        // Act
        PaginationResponse<GlossaryEntryResponse> terms =
            await _factory.TranslatorClient().GetTermsAsync($"?search={Uri.EscapeDataString("…")}");

        // Assert
        terms.Items.ShouldHaveSingleItem().EnglishTerm.ShouldBe("… Trainer");
    }

    [Fact]
    public async Task List_WithASearchThatMatchesNothing_ShouldReturnAnEmptyPage()
    {
        // Act
        PaginationResponse<GlossaryEntryResponse> terms = await _factory.TranslatorClient().GetTermsAsync("?search=Balrog");

        // Assert
        terms.Items.ShouldBeEmpty();
        terms.TotalCount.ShouldBe(0);
    }

    [Fact]
    public async Task List_TheSecondPage_ShouldGoOnFromTheFirst()
    {
        // Act
        PaginationResponse<GlossaryEntryResponse> terms =
            await _factory.TranslatorClient().GetTermsAsync("?page=2&pageSize=3");

        // Assert
        terms.Items.ShouldHaveSingleItem().EnglishTerm.ShouldBe("shirriff");
        terms.TotalPages.ShouldBe(2);
    }

    public ListGlossaryEntriesTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }
}
