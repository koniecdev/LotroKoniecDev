using LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;
using Microsoft.Playwright;
using Shouldly;

namespace LotroKoniecDev.Frontend.E2E.Tests.Flows;

/// <summary>
/// #370: a whole quest from one page. Only a browser shows which button posts which ticks, and what Back does to a
/// tick. Each flow saves texts of a quest of its own.
/// </summary>
public sealed class CatalogEntryTests : E2ETestBase
{
    private const int QuestOfTheBackFlow = 2;

    private static readonly LocatorWaitForOptions LongWait = new() { Timeout = 30_000 };

    private ILocator Boxes => Page.GetByRole(AriaRole.Checkbox, new() { Name = "Zaznacz do zatwierdzenia", Exact = true });

    private string FullQuestAddress => $"{Fixture.FrontendBaseUrl}/catalog/Quest/{CatalogSeed.FullQuestDid}";

    [Fact]
    public async Task A_quest_is_opened_from_the_list_translated_and_approved_on_its_page()
    {
        // Arrange
        await SeedAsync();
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}/catalog?search={Fixture.Catalog.FullQuestToken}");

        // Act: from the list to the quest, and from its second goal to the editor
        await Page.GetByRole(AriaRole.Link, new() { Name = $"Quest of {Fixture.Catalog.FullQuestToken}", Exact = true }).ClickAsync();
        await Page.GetByRole(AriaRole.Heading, new() { Name = $"Quest of {Fixture.Catalog.FullQuestToken}", Exact = true }).WaitForAsync(LongWait);
        string[] headings = [.. await Page.Locator("th[scope=rowgroup]").AllTextContentsAsync()];
        string progressBefore = await Page.Locator(".entry-progress .progress-caption").First.InnerTextAsync();
        await RowOf("Second goal").GetByRole(AriaRole.Link, new() { Name = "Edytuj", Exact = true }).ClickAsync();
        await PolishField(Page).WaitForAsync(LongWait);
        string editorAddress = Page.Url;
        await SaveAsync(Page, $"Drugi cel {Fixture.Catalog.FullQuestToken}");

        // Act: one press ticks the text and the other one approves it
        await Page.GotoAsync(FullQuestAddress);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Zaznacz gotowe (1)", Exact = true }).ClickAsync();
        await Page.GetByText("Zaznaczone teksty: 1.").WaitForAsync(LongWait);
        bool ticked = await Boxes.IsCheckedAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Zatwierdź zaznaczone", Exact = true }).ClickAsync();
        await Page.GetByText("Zatwierdzono 1 tłumaczenie.", new() { Exact = true }).WaitForAsync(LongWait);

        // Assert
        headings.ShouldBe(["Ogólne", "Krok 1", "Krok 2", "Po krokach", "Pozostałe teksty"]);
        editorAddress.ShouldEndWith($"?entry=Quest%2F{CatalogSeed.FullQuestDid}&search={Fixture.Catalog.FullQuestToken}");
        ticked.ShouldBeTrue();
        progressBefore.ShouldBe("Zatwierdzone: 0 z 6 (0%)");
        (await Page.Locator(".entry-progress .progress-caption").First.InnerTextAsync()).ShouldBe("Zatwierdzone: 1 z 6 (17%)");
        (await RowOf("Second goal").Locator(".col-status").TextContentAsync())!.Trim().ShouldBe("Zatwierdzone");
        (await Boxes.CountAsync()).ShouldBe(0);
        CspViolations.ShouldBeEmpty();
    }

    [Fact]
    public async Task Back_never_puts_an_old_tick_on_a_newer_text()
    {
        // Arrange: a tick on the first text of the row.
        await SeedAsync();
        string questAddress = $"{Fixture.FrontendBaseUrl}/catalog/Quest/{CatalogSeed.DidOf(QuestOfTheBackFlow)}";
        await Page.GotoAsync(questAddress);
        string editorAddress = await EditorAddressAsync();
        IPage otherTab = await Context.NewPageAsync();
        await otherTab.GotoAsync(editorAddress);
        await SaveAsync(otherTab, "Pierwszy tekst");
        await Page.GotoAsync(questAddress);
        await Boxes.CheckAsync();

        // Act: another person saves a newer text, and the admin comes back to the page.
        await otherTab.GotoAsync(editorAddress);
        await SaveAsync(otherTab, "Drugi tekst");
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}/terms");
        await Page.GoBackAsync(new() { WaitUntil = WaitUntilState.Load });
        await Page.GetByText("Drugi tekst", new() { Exact = true }).WaitForAsync(LongWait);

        // Assert
        (await Boxes.IsCheckedAsync()).ShouldBeFalse();
    }

    [Theory]
    [InlineData(360)]
    [InlineData(390)]
    [InlineData(900)]
    public async Task Page_never_scrolls_sideways(int width)
    {
        // Arrange
        await SeedAsync();
        await Page.SetViewportSizeAsync(width, 844);

        // Act
        await Page.GotoAsync(FullQuestAddress);
        await Page.Locator("details.entry-folded > summary").ClickAsync();
        await Page.WaitForFontsAsync();
        bool scrollsSideways = await Page.EvaluateAsync<bool>(
            "document.scrollingElement.scrollWidth > document.scrollingElement.clientWidth");

        // Assert: a wide table scrolls inside its own box
        scrollsSideways.ShouldBeFalse();
    }

    public CatalogEntryTests(PlaywrightStackFixture fixture) : base(fixture)
    {
    }

    private async Task SeedAsync()
    {
        await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        await Fixture.TranslationRows.EnsureSeededAsync(Page, Fixture.FrontendBaseUrl);
        await Fixture.Catalog.EnsureSeededAsync(Page, Fixture.FrontendBaseUrl);
    }

    private ILocator RowOf(string start) =>
        Page.GetByRole(AriaRole.Row).Filter(new() { HasText = $"{start} of {Fixture.Catalog.FullQuestToken}" });

    private async Task<string> EditorAddressAsync()
    {
        string href = await Page.GetByRole(AriaRole.Link, new() { Name = "Edytuj", Exact = true }).GetAttributeAsync("href")
            ?? throw new InvalidOperationException("The link to the editor has no address.");
        return new Uri(new Uri(Fixture.FrontendBaseUrl), href).AbsoluteUri;
    }

    private static ILocator PolishField(IPage page) =>
        page.GetByLabel("Tłumaczenie polskie", new() { Exact = true });

    private static async Task SaveAsync(IPage page, string text)
    {
        await PolishField(page).FillAsync(text);
        await page.GetByRole(AriaRole.Button, new() { Name = "Zapisz", Exact = true }).ClickAsync();
        await page.GetByText("Tłumaczenie zapisano.", new() { Exact = true }).WaitForAsync(LongWait);
    }
}
