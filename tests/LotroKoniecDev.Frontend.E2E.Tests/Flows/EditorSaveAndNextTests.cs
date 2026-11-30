using System.Collections.Specialized;
using System.Web;
using LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;
using Microsoft.Playwright;
using Shouldly;

namespace LotroKoniecDev.Frontend.E2E.Tests.Flows;

/// <summary>
/// #1490: "Zapisz i następny", #1585: "Następny", and #1571: the slip stop before a save and „Zapisz mimo
/// to”, in a real browser, which alone posts the pressed button's value and the textarea's text the way the
/// page tests assume. The rows come from the shared seed (<see cref="TranslationRowsSeed"/>); the flows touch
/// different rows, so their order does not matter. The seeded English ends with no full stop, so the typed
/// Polish has none either, unless the flow wants the stop.
/// </summary>
public sealed class EditorSaveAndNextTests : E2ETestBase
{
    private const string PageSize = "25";
    private const string SaveAndNext = "Zapisz i następny";
    private const string Next = "Następny";
    private const string SaveAnyway = "Zapisz mimo to";
    private const string StopLine = "Tekst nie jest jeszcze zapisany. Popraw go albo zapisz mimo to.";
    private static readonly LocatorWaitForOptions LongWait = new() { Timeout = 30_000 };

    [Fact]
    public async Task Save_and_next_walks_an_untranslated_search_row_by_row()
    {
        // Arrange: each save makes the row a draft, so it leaves "Nieprzetłumaczone" (spec 0018).
        await OpenListAsync(Fixture.TranslationRows.SaveAndNextToken, status: "Untranslated");
        await Page.GetByRole(AriaRole.Link, new() { Name = "Edytuj", Exact = true }).First.ClickAsync();
        await WaitForTheEnglishOfRowAsync(1);

        // Act & Assert: three presses, each opens the row that came next in this list.
        foreach (int nextRow in new[] { 2, 3, 4 })
        {
            await Page.GetByLabel("Tłumaczenie polskie", new() { Exact = true }).FillAsync($"Wiersz {nextRow - 1}");
            await Page.GetByRole(AriaRole.Button, new() { Name = SaveAndNext, Exact = true }).ClickAsync();
            await WaitForTheEnglishOfRowAsync(nextRow);
            (await Page.GetByText("Poprzednie tłumaczenie zapisano.", new() { Exact = true }).IsVisibleAsync()).ShouldBeTrue();
            NameValueCollection query = QueryOf(Page.Url);
            query["search"].ShouldBe(Fixture.TranslationRows.SaveAndNextToken);
            query["status"].ShouldBe("Untranslated");
            query["place"].ShouldNotBeNullOrEmpty();
        }
    }

    [Fact]
    public async Task Save_and_next_on_the_last_row_of_a_page_opens_the_first_row_of_the_next_page()
    {
        // Arrange: no status filter, so the saved row stays where it is; row 25 is the last of page 1.
        await OpenListAsync(Fixture.TranslationRows.SaveAndNextToken, status: null);
        await Page.GetByRole(AriaRole.Link, new() { Name = "Edytuj", Exact = true }).Nth(24).ClickAsync();
        await WaitForTheEnglishOfRowAsync(25);

        // Act
        await Page.GetByLabel("Tłumaczenie polskie", new() { Exact = true }).FillAsync("Ostatni na stronie");
        await Page.GetByRole(AriaRole.Button, new() { Name = SaveAndNext, Exact = true }).ClickAsync();
        await WaitForTheEnglishOfRowAsync(26);
        (await Page.GetByText("Poprzednie tłumaczenie zapisano.", new() { Exact = true }).IsVisibleAsync()).ShouldBeTrue();
        await Page.GetByRole(AriaRole.Link, new() { Name = "Wróć do listy" }).ClickAsync();
        await Page.WaitForURLAsync(url => new Uri(url).AbsolutePath == "/translations");

        // Assert
        await Page.GetByText("Strona 2 z 2", new() { Exact = true }).WaitForAsync(LongWait);
        QueryOf(Page.Url)["page"].ShouldBe("2");
    }

    [Fact]
    public async Task An_approved_row_passed_with_no_edit_stays_approved()
    {
        // Arrange: a text that starts with a line break, which a textarea drops unless the page writes one
        // before it (spec 0018). An Enter is a slip (#1580), so the text goes through „Zapisz mimo to”. The
        // search finds only this row, so the press ends on the list.
        await OpenListAsync($"Row 30 of {Fixture.TranslationRows.SaveAndNextToken}", status: null);
        await Page.GetByRole(AriaRole.Link, new() { Name = "Edytuj", Exact = true }).ClickAsync();
        await WaitForTheEnglishOfRowAsync(30);
        await Page.GetByLabel("Tłumaczenie polskie", new() { Exact = true }).FillAsync("\nLinia pierwsza\nLinia druga");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Zapisz", Exact = true }).ClickAsync();
        await Page.GetByText(StopLine, new() { Exact = true }).WaitForAsync(LongWait);
        await Page.GetByRole(AriaRole.Button, new() { Name = SaveAnyway, Exact = true }).ClickAsync();
        await Page.GetByText("Tłumaczenie zapisano.", new() { Exact = true }).WaitForAsync(LongWait);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Zatwierdź", Exact = true }).ClickAsync();
        await Page.GetByText("Tłumaczenie zatwierdzono i dołączono do dystrybucji.", new() { Exact = true })
            .WaitForAsync(LongWait);

        // Act
        await Page.GetByRole(AriaRole.Button, new() { Name = SaveAndNext, Exact = true }).ClickAsync();
        await Page.WaitForURLAsync(url => new Uri(url).AbsolutePath == "/translations");

        // Assert: nothing was saved, so the row is still approved and the note says only that the list ended.
        await Page.GetByText("To był ostatni wiersz tej listy.", new() { Exact = true }).WaitForAsync(LongWait);
        QueryOf(Page.Url)["lastRow"].ShouldBe("unchanged");
        (await Page.Locator("table.data-table tbody tr").First.InnerTextAsync()).ShouldContain("Zatwierdzone");
    }

    [Fact]
    public async Task Next_moves_on_from_an_empty_field_and_from_a_typed_text_and_saves_neither()
    {
        // Arrange: no status filter, so the rows keep their order whatever the other flows saved.
        await OpenListAsync(Fixture.TranslationRows.SaveAndNextToken, status: null);
        await ListRow(10).GetByRole(AriaRole.Link, new() { Name = "Edytuj", Exact = true }).ClickAsync();
        await WaitForTheEnglishOfRowAsync(10);

        // Act: an empty field, which "Zapisz i następny" refuses, then a typed text, which a save would keep.
        await Page.GetByRole(AriaRole.Button, new() { Name = Next, Exact = true }).ClickAsync();
        await WaitForTheEnglishOfRowAsync(11);
        bool savedLineAfterTheEmptyField =
            await Page.GetByText("Poprzednie tłumaczenie zapisano.", new() { Exact = true }).IsVisibleAsync();
        await Page.GetByLabel("Tłumaczenie polskie", new() { Exact = true }).FillAsync("Wiersz 11");
        await Page.GetByRole(AriaRole.Button, new() { Name = Next, Exact = true }).ClickAsync();
        await WaitForTheEnglishOfRowAsync(12);
        await Page.GetByRole(AriaRole.Link, new() { Name = "Wróć do listy" }).ClickAsync();
        await Page.WaitForURLAsync(url => new Uri(url).AbsolutePath == "/translations");
        await ListRow(11).WaitForAsync(LongWait);

        // Assert
        savedLineAfterTheEmptyField.ShouldBeFalse();
        (await ListRow(10).InnerTextAsync()).ShouldContain("Nieprzetłumaczone");
        (await ListRow(11).InnerTextAsync()).ShouldContain("Nieprzetłumaczone");
    }

    [Fact]
    public async Task A_text_with_a_slip_stops_before_the_save_and_saves_once_it_is_fixed()
    {
        // Arrange: row 13, which no other flow opens. The full stop is a slip: the English has none.
        await OpenListAsync(Fixture.TranslationRows.SaveAndNextToken, status: null);
        await ListRow(13).GetByRole(AriaRole.Link, new() { Name = "Edytuj", Exact = true }).ClickAsync();
        await WaitForTheEnglishOfRowAsync(13);
        ILocator translation = Page.GetByLabel("Tłumaczenie polskie", new() { Exact = true });
        await translation.FillAsync("Wiersz 13.");

        // Act
        await Page.GetByRole(AriaRole.Button, new() { Name = "Zapisz", Exact = true }).ClickAsync();
        await Page.Locator(".slip-stop").GetByText(StopLine, new() { Exact = true }).WaitForAsync(LongWait);
        string addressOfTheStop = Page.Url;
        string textOfTheStop = await translation.InputValueAsync();
        bool savedLineAtTheStop = await Page.GetByText("Tłumaczenie zapisano.", new() { Exact = true }).IsVisibleAsync();
        await translation.FillAsync("Wiersz 13");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Zapisz", Exact = true }).ClickAsync();

        // Assert: the stop saved nothing, and the fixed text went through.
        await Page.GetByText("Tłumaczenie zapisano.", new() { Exact = true }).WaitForAsync(LongWait);
        QueryOf(addressOfTheStop)["saved"].ShouldBeNull();
        textOfTheStop.ShouldBe("Wiersz 13.");
        savedLineAtTheStop.ShouldBeFalse();
        QueryOf(Page.Url)["saved"].ShouldBe("true");
        (await translation.InputValueAsync()).ShouldBe("Wiersz 13");
    }

    [Fact]
    public async Task Zapisz_mimo_to_after_Zapisz_saves_the_text_as_it_stands()
    {
        // Arrange: row 14, which no other flow opens.
        await OpenListAsync(Fixture.TranslationRows.SaveAndNextToken, status: null);
        await ListRow(14).GetByRole(AriaRole.Link, new() { Name = "Edytuj", Exact = true }).ClickAsync();
        await WaitForTheEnglishOfRowAsync(14);
        await Page.GetByLabel("Tłumaczenie polskie", new() { Exact = true }).FillAsync("Wiersz 14.");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Zapisz", Exact = true }).ClickAsync();
        await Page.GetByText(StopLine, new() { Exact = true }).WaitForAsync(LongWait);

        // Act
        await Page.GetByRole(AriaRole.Button, new() { Name = SaveAnyway, Exact = true }).ClickAsync();

        // Assert: the saved row shows the slip as advice, as every page view does (#1489).
        await Page.GetByText("Tłumaczenie zapisano.", new() { Exact = true }).WaitForAsync(LongWait);
        (await Page.GetByLabel("Tłumaczenie polskie", new() { Exact = true }).InputValueAsync()).ShouldBe("Wiersz 14.");
        (await Page.Locator(".translation-slips").InnerTextAsync()).ShouldContain("Inny znak na końcu niż w angielskim");
        (await Page.Locator(".slip-stop").CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Zapisz_mimo_to_after_Zapisz_i_nastepny_saves_and_opens_the_next_row()
    {
        // Arrange: row 15, which no other flow opens; „Zapisz mimo to” repeats the pressed button (spec 0018).
        await OpenListAsync(Fixture.TranslationRows.SaveAndNextToken, status: null);
        await ListRow(15).GetByRole(AriaRole.Link, new() { Name = "Edytuj", Exact = true }).ClickAsync();
        await WaitForTheEnglishOfRowAsync(15);
        await Page.GetByLabel("Tłumaczenie polskie", new() { Exact = true }).FillAsync("Wiersz 15.");
        await Page.GetByRole(AriaRole.Button, new() { Name = SaveAndNext, Exact = true }).ClickAsync();
        await Page.GetByText(StopLine, new() { Exact = true }).WaitForAsync(LongWait);

        // Act
        await Page.GetByRole(AriaRole.Button, new() { Name = SaveAnyway, Exact = true }).ClickAsync();

        // Assert
        await WaitForTheEnglishOfRowAsync(16);
        (await Page.GetByText("Poprzednie tłumaczenie zapisano.", new() { Exact = true }).IsVisibleAsync()).ShouldBeTrue();
    }

    public EditorSaveAndNextTests(PlaywrightStackFixture fixture) : base(fixture)
    {
    }

    private static NameValueCollection QueryOf(string url) =>
        HttpUtility.ParseQueryString(new Uri(url).Query);

    private ILocator ListRow(int row) =>
        Page.Locator("table.data-table tbody tr", new() { HasTextString = $"Row {row:00} of {Fixture.TranslationRows.SaveAndNextToken}" });

    private async Task OpenListAsync(string search, string? status)
    {
        await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        await Fixture.TranslationRows.EnsureSeededAsync(Page, Fixture.FrontendBaseUrl);

        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}/translations");
        await Page.GetByLabel("Wyszukaj", new() { Exact = true }).FillAsync(search);
        if (status is not null)
        {
            await Page.GetByLabel("Status", new() { Exact = true }).SelectOptionAsync(status);
        }

        await Page.GetByLabel("Na stronie", new() { Exact = true }).SelectOptionAsync(PageSize);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Filtruj", Exact = true }).ClickAsync();
        await Page.WaitForURLAsync(url => QueryOf(url)["search"] == search);
        await Page.GetByRole(AriaRole.Link, new() { Name = "Edytuj", Exact = true }).First.WaitForAsync(LongWait);
    }

    /// <summary>
    /// Waits for the new page, not for a line the old page may still show: every row's English is its own.
    /// </summary>
    private Task WaitForTheEnglishOfRowAsync(int row) =>
        Page.Locator(".editor-source", new() { HasTextString = $"Row {row:00} of {Fixture.TranslationRows.SaveAndNextToken}" })
            .First
            .WaitForAsync(LongWait);
}
