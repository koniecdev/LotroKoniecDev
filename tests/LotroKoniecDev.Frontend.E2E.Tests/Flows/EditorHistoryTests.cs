using LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;
using Microsoft.Playwright;
using Shouldly;

namespace LotroKoniecDev.Frontend.E2E.Tests.Flows;

/// <summary>
/// The editor's history and the restore of an older version (#50), as the admin on a phone. One flow, because a
/// restore needs two approved versions first. The row is the only one of its group, so no other flow sees it.
/// </summary>
public sealed class EditorHistoryTests : E2ETestBase
{
    private const string Newer = "Nowszy tekst";
    private static readonly LocatorWaitForOptions LongWait = new() { Timeout = 30_000 };

    /// <summary>Long, and with one word no line of a phone can hold.</summary>
    private static readonly string Older = $"Starszy tekst {new string('ą', 200)} {string.Join(' ', Enumerable.Repeat("Śródziemie", 60))}";

    [Fact]
    public async Task Restore_puts_the_older_version_back_and_the_history_fits_a_phone()
    {
        // Arrange
        await OpenTheRowAsync();
        await SaveAndApproveAsync(Older);
        await SaveAndApproveAsync(Newer);
        await Page.WaitForFontsAsync();
        ILocator entries = Page.Locator("section.translation-history li");
        int entriesBefore = await entries.CountAsync();
        ILocator restore = Page.GetByRole(AriaRole.Button, new() { Name = "Przywróć tę wersję", Exact = true });
        int restoreButtonsBefore = await restore.CountAsync();
        LocatorBoundingBoxResult panel = await Page.Locator("section.translation-history").RequireBoundingBoxAsync();
        LocatorBoundingBoxResult button = await restore.RequireBoundingBoxAsync();
        int pageWidth = await Page.EvaluateAsync<int>("() => document.documentElement.scrollWidth");

        // Act
        await restore.ClickAsync();
        await Page.GetByText("Starszą wersję przywrócono i dołączono do dystrybucji.", new() { Exact = true }).WaitForAsync(LongWait);

        // Assert: the two versions and one new entry on top, which is the text in the game.
        entriesBefore.ShouldBe(2);
        restoreButtonsBefore.ShouldBe(1);
        (await entries.CountAsync()).ShouldBe(3);
        string newest = await entries.First.InnerTextAsync();
        newest.ShouldContain("Przywrócona starsza wersja z ");
        newest.ShouldContain("W grze");
        newest.ShouldContain(Older);
        (await restore.CountAsync()).ShouldBe(1, "only the newer text can come back: the older one is in the game");
        (await Page.GetByLabel("Tłumaczenie polskie", new() { Exact = true }).InputValueAsync()).ShouldBe(Older);

        pageWidth.ShouldBeLessThanOrEqualTo(390);
        button.X.ShouldBeGreaterThanOrEqualTo(panel.X);
        (button.X + button.Width).ShouldBeLessThanOrEqualTo(panel.X + panel.Width);
    }

    public EditorHistoryTests(PlaywrightStackFixture fixture) : base(fixture)
    {
    }

    private async Task OpenTheRowAsync()
    {
        await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        await Fixture.TranslationRows.EnsureSeededAsync(Page, Fixture.FrontendBaseUrl);

        await Page.SetViewportSizeAsync(390, 844);
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}/translations");
        await Page.GetByLabel("Wyszukaj", new() { Exact = true }).FillAsync(Fixture.TranslationRows.HistoryToken);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Filtruj", Exact = true }).ClickAsync();
        await Page.GetByRole(AriaRole.Link, new() { Name = "Edytuj", Exact = true }).First.ClickAsync();
        await Page.GetByLabel("Tłumaczenie polskie", new() { Exact = true }).WaitForAsync(LongWait);
    }

    private async Task SaveAndApproveAsync(string polish)
    {
        await Page.GetByLabel("Tłumaczenie polskie", new() { Exact = true }).FillAsync(polish);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Zapisz", Exact = true }).ClickAsync();
        await Page.GetByText("Tłumaczenie zapisano.", new() { Exact = true }).WaitForAsync(LongWait);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Zatwierdź", Exact = true }).ClickAsync();
        await Page.GetByText("Tłumaczenie zatwierdzono i dołączono do dystrybucji.", new() { Exact = true }).WaitForAsync(LongWait);
    }
}
