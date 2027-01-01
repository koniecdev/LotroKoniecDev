using LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;
using Microsoft.Playwright;
using Shouldly;

namespace LotroKoniecDev.Frontend.E2E.Tests.Flows;

/// <summary>
/// The sums of the catalog on „Panel” (#372): they agree with the start page of the catalog, and a row opens that
/// page at its own place.
/// </summary>
public sealed class DashboardCatalogTests : E2ETestBase
{
    private const string Story = "Fabuła";

    /// <summary>
    /// The heading of every place on the start page, with the quests and deeds of its rows, parts left out. The text
    /// inside a closed group has no <c>innerText</c>.
    /// </summary>
    private const string PlacesOfTheStartPage =
        """
        places => places.map(place => {
            const heading = place.querySelector('h2, h3').innerText;
            const links = place.querySelectorAll(
                '.catalog-rows:not(.catalog-rows .catalog-rows) > li > .catalog-row a, .catalog-rows:not(.catalog-rows .catalog-rows) > li > details > .catalog-row a');
            const entries = [...links].reduce((sum, link) => sum + Number(link.textContent.match(/\d+$/)[0]), 0);
            return `${heading}: ${entries}`;
        })
        """;

    private static readonly LocatorWaitForOptions LongWait = new() { Timeout = 30_000 };

    private ILocator Rows => Page.Locator(".catalog-sum");

    private ILocator StoryRow => Page.GetByRole(AriaRole.Link, new() { Name = Story });

    private ILocator StoryGroup => Page.Locator("[data-catalog-group]").Filter(new() { Has = Page.Locator($"summary h2:text-is('{Story}')") });

    private string PanelAddress => $"{Fixture.FrontendBaseUrl}/dashboard";

    [Fact]
    public async Task The_panel_adds_up_the_rows_of_the_start_page_of_the_catalog()
    {
        // Arrange
        await SeedAsync();

        // Act
        await Page.GotoAsync(PanelAddress);
        await Rows.First.WaitForAsync(LongWait);
        string[] sums = [.. await Rows.EvaluateAllAsync<string[]>(
            "rows => rows.map(row => `${row.querySelector('.catalog-sum-name').innerText}: ${row.querySelector('.catalog-sum-entries').innerText.match(/\\d+$/)[0]}`)")];
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}/catalog");
        await StoryGroup.WaitForAsync(LongWait);
        string[] places = await Page.Locator("[data-catalog-range], [data-catalog-group]:not(:has([data-catalog-range]))")
            .EvaluateAllAsync<string[]>(PlacesOfTheStartPage);

        // Assert
        sums.Length.ShouldBeGreaterThan(3);
        sums.ShouldBe(places);
        CspViolations.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_row_of_the_panel_opens_the_start_page_at_its_closed_group(bool onAFullLoad)
    {
        // Arrange: a window so low that the group is far below it.
        await SeedAsync();
        await Page.SetViewportSizeAsync(1280, 500);
        await Page.GotoAsync(PanelAddress);
        await StoryRow.WaitForAsync(LongWait);

        // Act
        if (onAFullLoad)
        {
            string address = (await StoryRow.GetAttributeAsync("href")).ShouldNotBeNull();
            await Page.GotoAsync($"{Fixture.FrontendBaseUrl}{address}");
        }
        else
        {
            await StoryRow.ClickAsync();
        }

        await StoryGroup.WaitForAsync(LongWait);
        // The browser moves to the place only after the whole page came.
        await Page.WaitForFunctionAsync("() => location.pathname === '/catalog' && window.scrollY > 0");

        // Assert
        LocatorBoundingBoxResult header = await StoryGroup.Locator("summary").RequireBoundingBoxAsync();
        LocatorBoundingBoxResult navbar = await Page.Locator("header.nav").RequireBoundingBoxAsync();
        header.Y.ShouldBeGreaterThanOrEqualTo(navbar.Y + navbar.Height);
        (header.Y + header.Height).ShouldBeLessThanOrEqualTo(500);
        (await StoryGroup.GetAttributeAsync("open")).ShouldBeNull();
        Page.Url.ShouldEndWith("/catalog#group-Story");
    }

    [Fact]
    public async Task The_keyboard_goes_on_from_the_group_that_a_row_opens()
    {
        // Arrange
        await SeedAsync();
        await Page.SetViewportSizeAsync(1280, 500);
        await Page.GotoAsync(PanelAddress);
        await StoryRow.WaitForAsync(LongWait);

        // Act
        await StoryRow.FocusAsync();
        await Page.Keyboard.PressAsync("Enter");
        await Page.WaitForFunctionAsync("() => location.pathname === '/catalog' && window.scrollY > 0");
        await Page.Keyboard.PressAsync("Tab");
        await Page.Keyboard.PressAsync("Enter");

        // Assert: the first Tab stands on the header of the group, and Enter opens it.
        (await StoryGroup.GetAttributeAsync("open")).ShouldNotBeNull();
    }

    [Theory]
    [InlineData(320)]
    [InlineData(390)]
    [InlineData(641)]
    [InlineData(900)]
    public async Task The_sums_fit_the_window(int width)
    {
        // Arrange
        await SeedAsync();
        await Page.SetViewportSizeAsync(width, 844);
        await Page.GotoAsync(PanelAddress);
        await Rows.First.WaitForAsync(LongWait);
        await Page.WaitForFontsAsync();

        // Act
        bool scrollsSideways = await Page.EvaluateAsync<bool>(
            "document.scrollingElement.scrollWidth > document.scrollingElement.clientWidth");
        int cutRows = await Rows.EvaluateAllAsync<int>("rows => rows.filter(row => row.scrollWidth > row.clientWidth).length");

        // Assert
        scrollsSideways.ShouldBeFalse();
        cutRows.ShouldBe(0);
    }

    /// <summary>A row can fit its box while a name in a narrow column covers the number next to it.</summary>
    [Theory]
    [InlineData(320)]
    [InlineData(390)]
    [InlineData(641)]
    [InlineData(900)]
    public async Task No_name_or_number_of_the_sums_spills_out_of_its_column(int width)
    {
        // Arrange
        await SeedAsync();
        await Page.SetViewportSizeAsync(width, 844);
        await Page.GotoAsync(PanelAddress);
        await Rows.First.WaitForAsync(LongWait);
        await Page.WaitForFontsAsync();

        // Act
        int spilledCells = await Page.Locator(".catalog-sum-name, .catalog-sum-entries").EvaluateAllAsync<int>(
            "cells => cells.filter(cell => cell.scrollWidth > cell.clientWidth).length");

        // Assert
        spilledCells.ShouldBe(0);
    }

    /// <summary>641 px is the narrowest window with the name, the number and the bar side by side.</summary>
    [Fact]
    public async Task No_name_of_the_sums_covers_a_number_with_a_very_large_browser_font()
    {
        // Arrange
        await SeedAsync();
        await Page.SetViewportSizeAsync(641, 844);
        await Page.GotoAsync(PanelAddress);
        await Rows.First.WaitForAsync(LongWait);
        await Page.EvaluateAsync("() => { document.documentElement.style.fontSize = '32px'; }");
        await Page.WaitForFontsAsync();

        // Act
        int spilledCells = await Page.Locator(".catalog-sum-name, .catalog-sum-entries").EvaluateAllAsync<int>(
            "cells => cells.filter(cell => cell.scrollWidth > cell.clientWidth).length");

        // Assert
        spilledCells.ShouldBe(0);
    }

    public DashboardCatalogTests(PlaywrightStackFixture fixture) : base(fixture)
    {
    }

    private async Task SeedAsync()
    {
        await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        await Fixture.TranslationRows.EnsureSeededAsync(Page, Fixture.FrontendBaseUrl);
        await Fixture.Catalog.EnsureSeededAsync(Page, Fixture.FrontendBaseUrl);
    }
}
