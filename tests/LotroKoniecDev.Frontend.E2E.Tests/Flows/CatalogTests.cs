using System.Collections.Specialized;
using System.Globalization;
using System.Web;
using LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;
using Microsoft.Playwright;
using Shouldly;

namespace LotroKoniecDev.Frontend.E2E.Tests.Flows;

/// <summary>
/// The catalog list over real data (spec 0008): the filters, the sort and the page work together with no script of
/// ours, and a phone shows the page without a sideways scroll.
/// </summary>
public sealed class CatalogTests : E2ETestBase
{
    private const string PageSize = "25";
    private static readonly LocatorWaitForOptions LongWait = new() { Timeout = 30_000 };

    private ILocator FirstName => Page.Locator("tbody tr").First.Locator("td").First;

    private ILocator NameHeader => Page.GetByRole(AriaRole.Columnheader, new() { Name = "Nazwa" });

    [Fact]
    public async Task Search_sort_and_page_work_together_through_the_address()
    {
        // Arrange
        await OpenCatalogAsync();

        // Act
        await Page.GetByLabel("Wyszukaj", new() { Exact = true }).FillAsync(Fixture.Catalog.Token);
        await Page.GetByLabel("Na stronie", new() { Exact = true }).SelectOptionAsync(PageSize);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Filtruj", Exact = true }).ClickAsync();
        await Page.GetByText("Strona 1 z 2", new() { Exact = true }).WaitForAsync(LongWait);
        string found = await Page.GetByText("Znaleziono:").InnerTextAsync();

        await NameHeader.GetByRole(AriaRole.Link).ClickAsync();
        await Page.Locator("th[aria-sort=ascending]", new() { HasText = "Nazwa" }).WaitForAsync(LongWait);
        string firstUp = await FirstName.InnerTextAsync();
        await NameHeader.GetByRole(AriaRole.Link).ClickAsync();
        await Page.Locator("th[aria-sort=descending]", new() { HasText = "Nazwa" }).WaitForAsync(LongWait);
        string firstDown = await FirstName.InnerTextAsync();
        await Page.Locator("nav.pager a[rel=next]").ClickAsync();
        await Page.GetByText("Strona 2 z 2", new() { Exact = true }).WaitForAsync(LongWait);

        // Assert
        found.ShouldBe(string.Create(CultureInfo.InvariantCulture, $"Znaleziono: {CatalogSeed.Quests}"));
        firstUp.ShouldBe(Fixture.Catalog.NameOf(1));
        firstDown.ShouldBe(Fixture.Catalog.NameOf(CatalogSeed.Quests));

        NameValueCollection address = HttpUtility.ParseQueryString(new Uri(Page.Url).Query);
        address["search"].ShouldBe(Fixture.Catalog.Token);
        address["sort"].ShouldBe("name:desc");
        address["page"].ShouldBe("2");
        address["pageSize"].ShouldBe(PageSize);
        (await Page.GetByLabel("Wyszukaj", new() { Exact = true }).InputValueAsync()).ShouldBe(Fixture.Catalog.Token);

        // The last quest of this order names one text we have and one we do not have.
        ILocator cells = Page.Locator("tbody tr").Locator("td");
        (await cells.AllInnerTextsAsync()).Take(3).ShouldBe([Fixture.Catalog.NameOf(CatalogSeed.QuestWithAMissingText), "Shire", "1"]);
        (await cells.Nth(3).Locator(".progress-caption").AllInnerTextsAsync()).ShouldBe(
            ["Zatwierdzone: 0 z 1 (0%)", "Brakujące teksty: 1 (nie ma ich w naszym eksporcie z gry)"]);
        CspViolations.ShouldBeEmpty();
    }

    /// <summary>
    /// A lock on the texts holds back the list alone, and one on the entries the categories too, as a database that
    /// wakes up does. No answer that comes later may draw the form again.
    /// </summary>
    [Theory]
    [InlineData("Translations", "")]
    [InlineData("CatalogEntries", "")]
    [InlineData("CatalogEntries", "Shire")]
    public async Task What_is_typed_while_the_page_loads_stays(string heldTable, string category)
    {
        // Arrange
        await OpenCatalogAsync();
        await Page.Locator(".results-meta").WaitForAsync(LongWait);
        Task held = await Fixture.HoldTranslationTableAsync(heldTable, TimeSpan.FromSeconds(4));

        // Act
        await Page.GotoAsync(
            $"{Fixture.FrontendBaseUrl}/catalog?search={Fixture.Catalog.Token}&category={category}",
            new PageGotoOptions { WaitUntil = WaitUntilState.Commit });
        await Page.Locator(".loading-indicator").WaitForAsync(LongWait);
        await Page.GetByLabel("Wyszukaj", new() { Exact = true }).FillAsync("Bree");
        await Page.GetByLabel("Rodzaj", new() { Exact = true }).SelectOptionAsync("Deed");
        await Page.GetByLabel("Postęp", new() { Exact = true }).SelectOptionAsync("Complete");
        await Page.GetByLabel("Na stronie", new() { Exact = true }).SelectOptionAsync(PageSize);
        bool stillLoading = await Page.Locator(".loading-indicator").IsVisibleAsync();
        await Page.GetByText($"Znaleziono: {CatalogSeed.Quests}", new() { Exact = true }).WaitForAsync(LongWait);
        await Page.Locator("#category option + option[value=Shire]").WaitForAsync(new() { State = WaitForSelectorState.Attached });
        await held;

        // Assert
        stillLoading.ShouldBeTrue();
        (await Page.GetByLabel("Wyszukaj", new() { Exact = true }).InputValueAsync()).ShouldBe("Bree");
        (await Page.GetByLabel("Rodzaj", new() { Exact = true }).InputValueAsync()).ShouldBe("Deed");
        (await Page.GetByLabel("Postęp", new() { Exact = true }).InputValueAsync()).ShouldBe("Complete");
        (await Page.GetByLabel("Na stronie", new() { Exact = true }).InputValueAsync()).ShouldBe(PageSize);
        (await Page.GetByLabel("Kategoria", new() { Exact = true }).InputValueAsync()).ShouldBe(category);
    }

    [Theory]
    [InlineData(360)]
    [InlineData(390)]
    [InlineData(900)]
    public async Task List_never_makes_the_page_scroll_sideways(int width)
    {
        // Arrange
        await OpenCatalogAsync();
        await Page.SetViewportSizeAsync(width, 844);

        // Act
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}/catalog?search={Fixture.Catalog.Token}");
        await Page.Locator(".results-meta").WaitForAsync(LongWait);
        await Page.WaitForFontsAsync();
        bool scrollsSideways = await Page.EvaluateAsync<bool>(
            "document.scrollingElement.scrollWidth > document.scrollingElement.clientWidth");

        // Assert
        scrollsSideways.ShouldBeFalse();
    }

    [Theory]
    [InlineData(390)]
    [InlineData(1280)]
    public async Task A_very_long_kind_from_the_address_stays_inside_the_page(int width)
    {
        // Arrange
        string kind = new('x', 400);
        await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        await Page.SetViewportSizeAsync(width, 844);

        // Act
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}/catalog?kind={kind}");
        string message = await Page.Locator(".empty p").InnerTextAsync();
        await Page.WaitForFontsAsync();
        bool formScrollsSideways = await Page.Locator("form.filter").EvaluateAsync<bool>("form => form.scrollWidth > form.clientWidth");
        bool messageScrollsSideways = await Page.Locator(".empty").EvaluateAsync<bool>("box => box.scrollWidth > box.clientWidth");

        // Assert: the kind is shown whole in the message, and neither place grows wider than the page
        message.ShouldContain(kind);
        formScrollsSideways.ShouldBeFalse();
        messageScrollsSideways.ShouldBeFalse();
    }

    public CatalogTests(PlaywrightStackFixture fixture) : base(fixture)
    {
    }

    private async Task OpenCatalogAsync()
    {
        await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        await Fixture.TranslationRows.EnsureSeededAsync(Page, Fixture.FrontendBaseUrl);
        await Fixture.Catalog.EnsureSeededAsync(Page, Fixture.FrontendBaseUrl);
        await Page.GetByRole(AriaRole.Link, new() { Name = "Katalog", Exact = true }).ClickAsync();
        await Page.GetByRole(AriaRole.Heading, new() { Name = "Katalog treści gry", Exact = true }).WaitForAsync(LongWait);
    }
}
