using System.Globalization;
using System.Text.RegularExpressions;
using LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;
using Microsoft.Playwright;
using Shouldly;

namespace LotroKoniecDev.Frontend.E2E.Tests.Flows;

/// <summary>
/// The start page of the catalog (#1974): from a zone to a quest and back, the zones with parts, and the search box
/// with its script and without it.
/// </summary>
public sealed class CatalogStartTests : E2ETestBase
{
    private const string Moria = "Moria";
    private const string Lothlorien = "Lothlórien";
    private const string Dunland = "Dunland";
    private const string Zones = "Krainy";
    private const string NoSuchName = "Nie ma takiej nazwy. Naciśnij Enter, żeby poszukać zadania.";

    private static readonly LocatorWaitForOptions LongWait = new() { Timeout = 30_000 };

    private ILocator SearchBox => Page.GetByLabel("Znajdź krainę, kategorię albo zadanie", new() { Exact = true });

    private ILocator Groups => Page.Locator("[data-catalog-group]");

    private ILocator OpenGroups => Page.Locator("[data-catalog-group][open]");

    /// <summary>The zones and the names of the groups that the reader sees, without the parts of a zone.</summary>
    private ILocator VisibleRows => Page.Locator(".panel-body > .catalog-rows > li:visible, .catalog-range > .catalog-rows > li:visible");

    private ILocator VisibleParts => Page.Locator("li details li:visible");

    private string StartPageAddress => $"{Fixture.FrontendBaseUrl}/catalog";

    [Fact]
    public async Task A_translator_goes_from_a_zone_to_a_quest_and_back_to_the_start_page()
    {
        // Arrange
        await SeedAsync();
        await OpenTheStartPageAsync();
        string[] ranges = [.. await Page.Locator("[data-catalog-range] h3").AllInnerTextsAsync()];
        string level = await RowOf(Moria).Locator("summary .catalog-levels").InnerTextAsync();

        // Act: a click on a link in the line of a zone opens the list and not the zone.
        await RowOf(Moria).Locator("summary").GetByRole(AriaRole.Link, new() { Name = $"Zadania {CatalogSeed.MoriaQuests}", Exact = true }).ClickAsync();
        await Page.GetByText($"Znaleziono: {CatalogSeed.MoriaQuests}", new() { Exact = true }).WaitForAsync(LongWait);
        string listAddress = Page.Url;
        string chosenName = await Page.Locator(".chosen-name").InnerTextAsync();

        // Act: the other filters keep the zone.
        await Page.GetByLabel("Wyszukaj", new() { Exact = true }).FillAsync("Entry 03");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Filtruj", Exact = true }).ClickAsync();
        await Page.GetByText("Znaleziono: 1", new() { Exact = true }).WaitForAsync(LongWait);
        await Page.Locator("tbody a").ClickAsync();
        await Page.GetByRole(AriaRole.Heading, new() { Name = $"Entry 03 of {Fixture.Catalog.StartPageToken}", Exact = true }).WaitForAsync(LongWait);
        await Page.GetByRole(AriaRole.Link, new() { Name = "← Katalog", Exact = true }).ClickAsync();
        await Page.GetByText("Znaleziono: 1", new() { Exact = true }).WaitForAsync(LongWait);
        string nameAfterTheWayBack = await Page.Locator(".chosen-name").InnerTextAsync();
        await Page.GetByRole(AriaRole.Link, new() { Name = "zmień", Exact = true }).ClickAsync();
        await Groups.First.WaitForAsync(LongWait);

        // Assert
        ranges.ShouldBe(["Poziom 1–50 · Eriador", "Poziom 51–65 · Moria, Lothlórien, Mirkwood", "Poziom 66–95 · Dunland, Rohan"]);
        level.ShouldBe("poziom 50–55");
        listAddress.ShouldBe($"{StartPageAddress}?kind=Quest&zone=Moria");
        chosenName.ShouldBe("Moria · zmień");
        nameAfterTheWayBack.ShouldBe("Moria · zmień");
        Page.Url.ShouldBe(StartPageAddress);
        CspViolations.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_zone_opens_to_its_parts_and_the_deeds_of_the_zone_have_a_list_of_their_own()
    {
        // Arrange
        await SeedAsync();
        await OpenTheStartPageAsync();

        // Act: the keyboard opens the zone, and Enter on a link in its line follows the link.
        await RowOf(Moria).Locator("summary").FocusAsync();
        await Page.Keyboard.PressAsync("Enter");
        string[] parts = [.. await VisibleParts.Locator(".catalog-name").AllInnerTextsAsync()];
        await VisibleParts.First.GetByRole(AriaRole.Link).ClickAsync();
        await Page.GetByText("Znaleziono: 2", new() { Exact = true }).WaitForAsync(LongWait);
        string partName = await Page.Locator(".chosen-name").InnerTextAsync();
        await OpenTheStartPageAsync();
        await RowOf(Moria).Locator("summary").GetByRole(AriaRole.Link, new() { Name = $"Czyny {CatalogSeed.MoriaDeeds}", Exact = true }).FocusAsync();
        await Page.Keyboard.PressAsync("Enter");
        await Page.GetByText($"Znaleziono: {CatalogSeed.MoriaDeeds}", new() { Exact = true }).WaitForAsync(LongWait);

        // Assert: by level, and the part that has only quests of a higher level stands later.
        parts.ShouldBe(["The Great Delving", "Silvertine Lodes", "Durin's Way", Moria]);
        partName.ShouldBe("Moria: The Great Delving · zmień");
        Page.Url.ShouldBe($"{StartPageAddress}?kind=Deed&zone=Moria");
    }

    [Fact]
    public async Task Typing_in_the_search_box_hides_the_names_that_do_not_match()
    {
        // Arrange
        await SeedAsync();
        await OpenTheStartPageAsync();
        int rowsBefore = await VisibleRows.CountAsync();

        // Act: with no accent and in another letter case.
        await SearchBox.FillAsync("LOTHLORIEN");
        string[] withoutAccent = [.. await VisibleRows.Locator(".catalog-name").AllInnerTextsAsync()];
        int groupsWithAMatch = await Groups.Locator("visible=true").Filter(new() { Has = Page.Locator("summary h2") }).CountAsync();

        // Act: the page says "Shire", and many people say "The Shire".
        await SearchBox.FillAsync("The Shire");
        string[] withTheArticle = [.. await VisibleRows.Locator(".catalog-name").AllInnerTextsAsync()];

        // Act: a part opens its zone, and the other parts hide.
        await SearchBox.FillAsync("silvertine");
        string[] zoneOfThePart = [.. await VisibleRows.Locator("summary .catalog-name").AllInnerTextsAsync()];
        string[] onlyPart = [.. await VisibleParts.Locator(".catalog-name").AllInnerTextsAsync()];

        // Act: a name in a closed group opens it.
        await SearchBox.FillAsync("book 10");
        string[] openGroups = [.. await OpenGroups.Locator("visible=true").Locator("summary h2").AllInnerTextsAsync()];
        string[] story = [.. await VisibleRows.Locator(".catalog-name").AllInnerTextsAsync()];

        // Act: nothing matches, and then the box is empty again.
        await SearchBox.FillAsync("zzz");
        bool saysSo = await Page.GetByText(NoSuchName, new() { Exact = true }).IsVisibleAsync();
        int rowsWithNoMatch = await VisibleRows.CountAsync();
        await SearchBox.FillAsync(string.Empty);

        // Assert
        withoutAccent.ShouldBe([Lothlorien]);
        withTheArticle.ShouldBe(["Shire"]);
        groupsWithAMatch.ShouldBe(1);
        zoneOfThePart.ShouldBe([Moria]);
        onlyPart.ShouldBe(["Silvertine Lodes"]);
        openGroups.ShouldBe(["Fabuła"]);
        story.ShouldBe(["Epic - Vol. I, Book 10: The City of the Kings"]);
        saysSo.ShouldBeTrue();
        rowsWithNoMatch.ShouldBe(0);
        (await Page.GetByText(NoSuchName, new() { Exact = true }).IsVisibleAsync()).ShouldBeFalse();
        (await VisibleRows.CountAsync()).ShouldBe(rowsBefore);
        (await OpenGroups.Locator("summary h2").AllInnerTextsAsync()).ShouldBe([Zones]);
        (await Page.Locator("li details[open]").CountAsync()).ShouldBe(0);
        CspViolations.ShouldBeEmpty();
    }

    /// <summary>No part of Dunland has the name of the zone, so only the zone's own name matches.</summary>
    [Fact]
    public async Task Typing_the_name_of_a_zone_keeps_all_its_parts_and_does_not_open_it()
    {
        // Arrange
        await SeedAsync();
        await OpenTheStartPageAsync();

        // Act
        await SearchBox.FillAsync("dunland");
        string[] zones = [.. await VisibleRows.Locator("summary .catalog-name").AllInnerTextsAsync()];
        string[] ranges = [.. await Page.Locator("[data-catalog-range] h3:visible").AllInnerTextsAsync()];
        int zonesTheSearchOpened = await Page.Locator("li details[open]").CountAsync();

        // Act: a zone that the reader opened before the search stays open.
        await SearchBox.FillAsync(string.Empty);
        await RowOf(Dunland).Locator("summary .catalog-name").ClickAsync();
        await SearchBox.FillAsync("dunland");
        string[] parts = [.. await VisibleParts.Locator(".catalog-name").AllInnerTextsAsync()];

        // Assert
        zones.ShouldBe([Dunland]);
        ranges.ShouldBe(["Poziom 66–95 · Dunland, Rohan"]);
        zonesTheSearchOpened.ShouldBe(0);
        parts.ShouldBe(["Bonevales", "Gravenwood"]);
    }

    /// <summary>The list and the chosen name write a part with its zone, and a reader can paste that.</summary>
    [Fact]
    public async Task Typing_the_whole_name_of_a_part_shows_only_that_part()
    {
        // Arrange
        await SeedAsync();
        await OpenTheStartPageAsync();

        // Act
        await SearchBox.FillAsync("Moria: Silvertine Lodes");
        string[] wholeName = [.. await Page.Locator(".catalog-name:visible").AllInnerTextsAsync()];
        await SearchBox.FillAsync("dunland:");
        string[] onlyTheZone = [.. await Page.Locator(".catalog-name:visible").AllInnerTextsAsync()];

        // Act: with the curly apostrophe that a phone types.
        await SearchBox.FillAsync("durin\u2019s");
        string[] fromAPhone = [.. await Page.Locator(".catalog-name:visible").AllInnerTextsAsync()];

        // Assert
        wholeName.ShouldBe([Moria, "Silvertine Lodes"]);
        onlyTheZone.ShouldBe([Dunland, "Bonevales", "Gravenwood"]);
        fromAPhone.ShouldBe([Moria, "Durin's Way"]);
    }

    [Fact]
    public async Task A_zone_opened_or_closed_by_the_reader_during_a_search_stays_that_way()
    {
        // Arrange
        await SeedAsync();
        await OpenTheStartPageAsync();
        await SearchBox.FillAsync("dunlan");

        // Act: opened by hand, it stays open for the next letter and after the search.
        await RowOf(Dunland).Locator("summary .catalog-name").ClickAsync();
        await SearchBox.FillAsync("dunland");
        int partsAtTheNextLetter = await VisibleParts.CountAsync();
        await SearchBox.FillAsync(string.Empty);
        string[] openAfterTheSearch = [.. await Page.Locator("li details[open] > summary .catalog-name").AllInnerTextsAsync()];

        // Act: the search opened Moria, and the reader closes it.
        await SearchBox.FillAsync("silver");
        int partsTheSearchShows = await VisibleParts.CountAsync();
        await RowOf(Moria).Locator("summary .catalog-name").ClickAsync();
        await SearchBox.FillAsync("silvertine");
        int partsAfterTheReaderClosedIt = await VisibleParts.CountAsync();

        // Assert
        partsAtTheNextLetter.ShouldBe(2);
        openAfterTheSearch.ShouldBe([Dunland]);
        partsTheSearchShows.ShouldBe(1);
        partsAfterTheReaderClosedIt.ShouldBe(0);
    }

    /// <summary>"The" goes from the typed text only as a whole word at its start.</summary>
    [Fact]
    public async Task Typing_the_alone_or_inside_a_name_looks_for_it()
    {
        // Arrange
        await SeedAsync();
        await OpenTheStartPageAsync();

        // Act
        await SearchBox.FillAsync("city of the kings");
        string[] insideAName = [.. await Page.Locator(".catalog-name:visible").AllInnerTextsAsync()];
        await SearchBox.FillAsync("the");
        string[] alone = [.. await Page.Locator(".catalog-name:visible").AllInnerTextsAsync()];

        // Assert
        insideAName.ShouldBe(["Epic - Vol. I, Book 10: The City of the Kings"]);
        alone.ShouldBe(
        [
            Moria, "The Great Delving", "Epic - Vol. I, Book 9: The Shores of Evendim", "Epic - Vol. I, Book 10: The City of the Kings"
        ]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Enter_looks_for_quests_with_that_name_also_without_our_script(bool withTheScript)
    {
        // Arrange
        await SeedAsync();
        if (!withTheScript)
        {
            await Page.RouteAsync(new Regex(@"/js/catalog-search\.[^/]*js$"), route => route.AbortAsync());
        }

        await OpenTheStartPageAsync();

        // Act
        await SearchBox.FillAsync($"of {Fixture.Catalog.StartPageToken}");
        int visibleRows = await VisibleRows.CountAsync();
        string[] groups = [.. await Groups.Locator("visible=true").Locator("summary h2").AllInnerTextsAsync()];
        await SearchBox.PressAsync("Enter");
        int quests = Fixture.Catalog.StartPageEntries.Count(entry => entry.Kind == "quest");
        await Page.GetByText(string.Create(CultureInfo.InvariantCulture, $"Znaleziono: {quests}"), new() { Exact = true }).WaitForAsync(LongWait);

        // Assert: without the script every zone and group is there.
        visibleRows.ShouldBe(withTheScript ? 0 : 4);
        groups.ShouldBe(withTheScript ? [] : [Zones, "Fabuła", "Frakcje"]);
        (await Page.Locator(".chosen-name").InnerTextAsync()).ShouldBe("Wszystkie · zmień");
    }

    [Fact]
    public async Task Back_to_the_start_page_shows_every_name_again()
    {
        // Arrange
        await SeedAsync();
        await OpenTheStartPageAsync();
        int rowsBefore = await VisibleRows.CountAsync();
        await SearchBox.FillAsync("silvertine");

        // Act
        await VisibleParts.First.GetByRole(AriaRole.Link).ClickAsync();
        await Page.GetByText("Znaleziono: 1", new() { Exact = true }).WaitForAsync(LongWait);
        await Page.GoBackAsync();
        await RowOf(Lothlorien).WaitForAsync(LongWait);
        string text = await SearchBox.InputValueAsync();
        int rowsAfter = await VisibleRows.CountAsync();
        int openZones = await Page.Locator("li details[open]").CountAsync();

        // Act: the script still works on a page that Blazor drew in place.
        await SearchBox.FillAsync("lothlorien");

        // Assert
        text.ShouldBeEmpty();
        rowsAfter.ShouldBe(rowsBefore);
        openZones.ShouldBe(0);
        (await VisibleRows.Locator(".catalog-name").AllInnerTextsAsync()).ShouldBe([Lothlorien]);
    }

    /// <summary>
    /// The lock holds the names back, as a database that wakes up does. The box is there at once, and what is typed
    /// into it applies when the names come, on a full load and on a page that Blazor changes in place.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_is_typed_before_the_names_load_applies_to_them(bool onAFullLoad)
    {
        // Arrange
        await SeedAsync();
        List<string> errors = [];
        Page.PageError += (_, error) => errors.Add(error);
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}/glossary");
        Task held = await Fixture.HoldTranslationTableAsync("CatalogEntries", TimeSpan.FromSeconds(3));

        // Act
        if (onAFullLoad)
        {
            await Page.GotoAsync(StartPageAddress, new PageGotoOptions { WaitUntil = WaitUntilState.Commit });
        }
        else
        {
            await Page.GetByRole(AriaRole.Link, new() { Name = "Katalog", Exact = true }).ClickAsync();
        }

        await Page.Locator(".loading-indicator").WaitForAsync(LongWait);
        await SearchBox.FillAsync("lothlorien");
        bool saysNothingWasFound = await Page.GetByText(NoSuchName, new() { Exact = true }).IsVisibleAsync();
        bool stillLoading = await Page.Locator(".loading-indicator").IsVisibleAsync();
        await RowOf(Lothlorien).WaitForAsync(LongWait);
        await Page.WaitForFunctionAsync("() => document.querySelector('[data-catalog-group][hidden]') !== null");
        await held;

        // Assert
        stillLoading.ShouldBeTrue();
        saysNothingWasFound.ShouldBeFalse();
        (await SearchBox.InputValueAsync()).ShouldBe("lothlorien");
        (await VisibleRows.Locator(".catalog-name").AllInnerTextsAsync()).ShouldBe([Lothlorien]);
        errors.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(360)]
    [InlineData(390)]
    [InlineData(1000)]
    [InlineData(1280)]
    public async Task The_start_page_never_scrolls_sideways(int width)
    {
        // Arrange: every group and zone is open, so every row takes part.
        await SeedAsync();
        await Page.SetViewportSizeAsync(width, 844);
        await OpenTheStartPageAsync();
        await Page.EvaluateAsync("document.querySelectorAll('details').forEach(details => { details.open = true; })");
        await Page.WaitForFontsAsync();

        // Act
        bool scrollsSideways = await Page.EvaluateAsync<bool>(
            "document.scrollingElement.scrollWidth > document.scrollingElement.clientWidth");
        int cutRows = await Page.Locator(".catalog-row").EvaluateAllAsync<int>(
            "rows => rows.filter(row => row.scrollWidth > row.clientWidth).length");

        // Assert
        scrollsSideways.ShouldBeFalse();
        cutRows.ShouldBe(0);
    }

    public CatalogStartTests(PlaywrightStackFixture fixture) : base(fixture)
    {
    }

    /// <summary>The row of a zone or a name, not the one of a part.</summary>
    private ILocator RowOf(string name) =>
        Page.Locator(".catalog-range > .catalog-rows > li").Filter(new() { Has = Page.Locator($".catalog-row > .catalog-name:text-is('{name}')") });

    private async Task SeedAsync()
    {
        await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        await Fixture.TranslationRows.EnsureSeededAsync(Page, Fixture.FrontendBaseUrl);
        await Fixture.Catalog.EnsureSeededAsync(Page, Fixture.FrontendBaseUrl);
    }

    private async Task OpenTheStartPageAsync()
    {
        await Page.GotoAsync(StartPageAddress);
        await RowOf(Lothlorien).WaitForAsync(LongWait);
    }
}
