using LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;
using Microsoft.Playwright;
using Shouldly;

namespace LotroKoniecDev.Frontend.E2E.Tests.Flows;

/// <summary>
/// #1589: two tabs on one row. The tag of the text a tab showed goes from its hidden field to the API, so the
/// tab that saves second is refused and shows the first one's text. Only a browser shows what Back does to a
/// typed text and to a hidden field. Each flow works on its own row of the shared seed
/// (<see cref="TranslationRowsSeed"/>). The seeded English ends with no full stop, so the typed Polish has none.
/// </summary>
public sealed class EditorStaleSaveTests : E2ETestBase
{
    private const string StaleLine = "Tekst tego wiersza zmienił się po otwarciu strony.";

    private static readonly LocatorWaitForOptions LongWait = new() { Timeout = 30_000 };

    [Fact]
    public async Task The_second_of_two_tabs_is_refused_and_its_second_press_saves()
    {
        // Arrange: both tabs show the empty row.
        string editorUrl = await OpenRowAsync(1);
        IPage otherTab = await Context.NewPageAsync();
        await otherTab.GotoAsync(editorUrl);
        await SaveAsync(otherTab, "Tekst pierwszej osoby");
        await otherTab.GetByText("Tłumaczenie zapisano.", new() { Exact = true }).WaitForAsync(LongWait);

        // Act
        await SaveAsync(Page, "Tekst drugiej osoby");
        await Page.GetByText(StaleLine, new() { Exact = false }).WaitForAsync(LongWait);
        string currentText = await Page.Locator(".current-row-text .editor-source").InnerTextAsync();
        string typedText = await PolishField(Page).InputValueAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Zapisz", Exact = true }).ClickAsync();

        // Assert
        await Page.GetByText("Tłumaczenie zapisano.", new() { Exact = true }).WaitForAsync(LongWait);
        currentText.ShouldBe("Tekst pierwszej osoby");
        typedText.ShouldBe("Tekst drugiej osoby");
        (await PolishField(Page).InputValueAsync()).ShouldBe("Tekst drugiej osoby");
    }

    [Fact]
    public async Task Back_brings_a_typed_text_back_only_while_the_row_shows_the_same_text()
    {
        // Arrange
        string editorUrl = await OpenRowAsync(2);
        await PolishField(Page).FillAsync("Niezapisany tekst");

        // Act: the row did not change, then another tab saved it.
        await LeaveAndGoBackAsync();
        string textWhileTheRowIsTheSame = await PolishField(Page).InputValueAsync();
        IPage otherTab = await Context.NewPageAsync();
        await otherTab.GotoAsync(editorUrl);
        await SaveAsync(otherTab, "Tekst z drugiej karty");
        await otherTab.GetByText("Tłumaczenie zapisano.", new() { Exact = true }).WaitForAsync(LongWait);
        await LeaveAndGoBackAsync();

        // Assert: the first value proves that this browser restores a text at all.
        textWhileTheRowIsTheSame.ShouldBe("Niezapisany tekst");
        (await PolishField(Page).InputValueAsync()).ShouldBe("Tekst z drugiej karty");
    }

    public EditorStaleSaveTests(PlaywrightStackFixture fixture) : base(fixture)
    {
    }

    private static ILocator PolishField(IPage page) =>
        page.GetByLabel("Tłumaczenie polskie", new() { Exact = true });

    private static async Task SaveAsync(IPage page, string text)
    {
        await PolishField(page).FillAsync(text);
        await page.GetByRole(AriaRole.Button, new() { Name = "Zapisz", Exact = true }).ClickAsync();
    }

    /// <returns>The row's editor address, loaded as a whole page, so a script of the list plays no part.</returns>
    private async Task<string> OpenRowAsync(int row)
    {
        await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        await Fixture.TranslationRows.EnsureSeededAsync(Page, Fixture.FrontendBaseUrl);

        string search = Uri.EscapeDataString($"Row {row:00} of {Fixture.TranslationRows.StaleSaveToken}");
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}/translations?search={search}");
        string href = (await Page.GetByRole(AriaRole.Link, new() { Name = "Edytuj", Exact = true }).GetAttributeAsync("href"))
            .ShouldNotBeNull();
        string editorUrl = new Uri(new Uri(Fixture.FrontendBaseUrl), href).AbsoluteUri;
        await Page.GotoAsync(editorUrl);
        await PolishField(Page).WaitForAsync(LongWait);
        return editorUrl;
    }

    /// <summary>Full page loads: a link inside the site is patched by Blazor's script, which drops a typed text.</summary>
    private async Task LeaveAndGoBackAsync()
    {
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}/terms");
        await Page.GoBackAsync(new() { WaitUntil = WaitUntilState.Load });
        await PolishField(Page).WaitForAsync(LongWait);
    }
}
