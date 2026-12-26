using LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;
using Microsoft.Playwright;
using Shouldly;

namespace LotroKoniecDev.Frontend.E2E.Tests.Flows;

/// <summary>
/// #1369: an agreed term from the glossary page to the save in the editor, against the real API and database.
/// The seed's row for this flow holds a token no other row has, and the flow adds that token as the term.
/// </summary>
public sealed class GlossaryTests : E2ETestBase
{
    private const string AgreedPolish = "Strażnik Północy";
    private const string Note = "lud, nie zawód";

    private static readonly LocatorWaitForOptions LongWait = new() { Timeout = 30_000 };

    [Fact]
    public async Task A_new_term_shows_in_the_editor_and_a_text_without_it_stops_the_save_once()
    {
        // Arrange
        string term = Fixture.TranslationRows.GlossaryToken;
        await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        await Fixture.TranslationRows.EnsureSeededAsync(Page, Fixture.FrontendBaseUrl);
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}/glossary");
        await Page.Locator("details.glossary-add > summary").ClickAsync();
        await Page.GetByLabel("Termin angielski", new() { Exact = true }).FillAsync(term);
        await Page.GetByLabel("Uzgodniony polski", new() { Exact = true }).FillAsync(AgreedPolish);
        await Page.GetByLabel("Kiedy używać (notatka)", new() { Exact = true }).FillAsync(Note);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Dodaj termin", Exact = true }).ClickAsync();
        await Page.GetByText("Dodano termin.", new() { Exact = true }).WaitForAsync(LongWait);

        // Act: open the row, save a text without the term, then save it anyway, then save a right text.
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}/translations?search={term}");
        await Page.GetByRole(AriaRole.Link, new() { Name = "Edytuj", Exact = true }).First.ClickAsync();
        await Page.GetByLabel("Tłumaczenie polskie", new() { Exact = true }).WaitForAsync(LongWait);
        string panel = await Page.Locator(".editor-glossary").InnerTextAsync();
        await SaveAsync("Porozmawiaj z nim", "Zapisz");
        await Page.GetByText("Tekst nie jest jeszcze zapisany. Popraw go albo zapisz mimo to.", new() { Exact = true }).WaitForAsync(LongWait);
        string warning = await Page.Locator(".translation-slips").InnerTextAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Zapisz mimo to", Exact = true }).ClickAsync();
        await Page.GetByText("Tłumaczenie zapisano.", new() { Exact = true }).WaitForAsync(LongWait);
        int warningsAfterMimoTo = await Page.Locator(".translation-slips").CountAsync();
        await SaveAsync("Porozmawiaj ze Strażnikiem Północy", "Zapisz");
        await Page.Locator(".translation-slips").WaitForAsync(new() { State = WaitForSelectorState.Detached, Timeout = 30_000 });
        int savedLines = await Page.GetByText("Tłumaczenie zapisano.", new() { Exact = true }).CountAsync();

        // Assert
        panel.ShouldContain(term);
        panel.ShouldContain(AgreedPolish);
        panel.ShouldContain(Note);
        warning.ShouldBe($"W angielskim jest termin „{term}”, a w tłumaczeniu brakuje ustalonego „{AgreedPolish}”.");
        warningsAfterMimoTo.ShouldBe(1);
        savedLines.ShouldBe(1);
    }

    [Fact]
    public async Task On_a_phone_the_glossary_page_never_scrolls_sideways()
    {
        // Arrange
        await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        await Page.SetViewportSizeAsync(390, 844);

        // Act
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}/glossary");
        await Page.Locator("details.glossary-add > summary").ClickAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Dodaj termin", Exact = true }).WaitForAsync(LongWait);
        bool scrollsSideways = await Page.EvaluateAsync<bool>(
            "() => document.documentElement.scrollWidth > document.documentElement.clientWidth");

        // Assert
        scrollsSideways.ShouldBeFalse();
    }

    public GlossaryTests(PlaywrightStackFixture fixture) : base(fixture)
    {
    }

    private async Task SaveAsync(string polish, string button)
    {
        await Page.GetByLabel("Tłumaczenie polskie", new() { Exact = true }).FillAsync(polish);
        await Page.GetByRole(AriaRole.Button, new() { Name = button, Exact = true }).ClickAsync();
    }
}
