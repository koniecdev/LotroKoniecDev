using System.Collections.Specialized;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Web;
using LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;
using Microsoft.Playwright;
using Shouldly;

namespace LotroKoniecDev.Frontend.E2E.Tests.Flows;

/// <summary>
/// #1493: a translator saves a short text from the list's own row form and stays on the same list. No script
/// of ours scrolls the page, so only the browser shows where it lands: the address's fragment scrolls to
/// the row, clear of the sticky navbar. Each flow works on a row below the fold of a 25-row page, so a
/// page that did not scroll fails. The rows come from the shared seed (<see cref="TranslationRowsSeed"/>).
/// The flows touch different rows, or a row whose status no flow checks, so their order does not matter.
/// The seeded English ends with no full stop, so the typed Polish has none either: a slip stops the save
/// (#1571), which two flows of their own check.
/// </summary>
public sealed class TranslationListInlineSaveTests : E2ETestBase
{
    private const string PageSize = "25";
    private const string Untranslated = "Untranslated";
    private const string StopLine = "Tekst nie jest jeszcze zapisany. Popraw go albo zapisz mimo to.";

    /// <summary>The computed background of a cell with no fill of its own.</summary>
    private const string Transparent = "rgba(0, 0, 0, 0)";

    private static readonly LocatorWaitForOptions LongWait = new() { Timeout = 30_000 };

    [Fact]
    public async Task Save_in_place_brings_the_same_list_back_at_the_saved_row()
    {
        // Arrange
        await OpenListAsync(status: null);

        // Act
        await SaveInPlaceAsync(RowWithGossipId(20), gossipId: 20, "Zapisane w miejscu");

        // Assert
        string savedRow = await WaitForTheSaveAsync();
        NameValueCollection query = QueryOf(Page.Url);
        query["search"].ShouldBe(Fixture.TranslationRows.InlineSaveToken);
        query["pageSize"].ShouldBe(PageSize);
        query["page"].ShouldBe("1");
        new Uri(Page.Url).Fragment.ShouldBe($"#saved-{savedRow}");
        ILocator row = Page.Locator($"tr#row-{savedRow}");
        string rowText = await row.InnerTextAsync();
        rowText.ShouldContain("Row 20 of");
        rowText.ShouldContain("Zapisane w miejscu");
        (await PolishCellOf(row).Locator(".inline-save-note").InnerTextAsync()).ShouldContain("Tłumaczenie zapisano.");
        (await Page.Locator("tr.row-note").CountAsync()).ShouldBe(0);
        (await row.GetAttributeAsync("class")).ShouldBe("row-saved");
        (await BackgroundOfAsync(PolishCellOf(row))).ShouldNotBe(Transparent);
        (await BackgroundOfAsync(PolishCellOf(RowWithGossipId(21)))).ShouldBe(Transparent);
        (await row.Locator("td").First.EvaluateAsync<string>("cell => getComputedStyle(cell).boxShadow"))
            .ShouldNotBe("none");
        ScrollPlace place = await ScrollPlaceOfAsync(row);
        place.ScrollY.ShouldBeGreaterThan(0);
        place.TargetTop.ShouldBeGreaterThanOrEqualTo(place.NavbarBottom - 1);
        place.TargetTop.ShouldBeLessThan(place.ViewportHeight);
    }

    [Fact]
    public async Task The_mark_and_the_note_come_back_after_the_next_page_and_Back()
    {
        // Arrange: row 20 again, whose status no flow checks.
        await OpenListAsync(status: null);
        await SaveInPlaceAsync(RowWithGossipId(20), gossipId: 20, "Zapisane przed powrotem");
        string savedRow = await WaitForTheSaveAsync();

        // Act: Blazor loads the list again in place on Back, where a :target mark would not come back (#1570).
        await Page.Locator("nav.pager a[rel=next]").ClickAsync();
        await Page.GetByText("Strona 2 z 2", new() { Exact = true }).WaitForAsync(LongWait);
        await Page.GoBackAsync();

        // Assert
        await Page.Locator($"tr#row-{savedRow}.row-saved .inline-save-note")
            .GetByText("Tłumaczenie zapisano.", new() { Exact = true })
            .WaitForAsync(LongWait);
    }

    [Fact]
    public async Task On_a_phone_the_save_brings_the_note_into_view()
    {
        // Arrange: on a phone the table scrolls sideways, and its Polish column starts past the right edge
        // (#1570). Row 20 again: no flow checks its status, so the status filter flow keeps its rows.
        await Page.SetViewportSizeAsync(390, 844);
        await OpenListAsync(status: null);

        // Act
        await SaveInPlaceAsync(RowWithGossipId(20), gossipId: 20, "Zapisane na telefonie");

        // Assert
        string savedRow = await WaitForTheSaveAsync();
        ILocator row = Page.Locator($"tr#row-{savedRow}");
        ILocator confirmation = PolishCellOf(row).Locator(".inline-save-note .status-success p");
        await Page.WaitForLoadStateAsync(LoadState.Load);
        (await IsOnScreenAsync(confirmation)).ShouldBeTrue();
        new Uri(Page.Url).Fragment.ShouldBe($"#saved-{savedRow}");
        ScrollPlace place = await ScrollPlaceOfAsync(row);
        place.TargetTop.ShouldBeGreaterThanOrEqualTo(place.NavbarBottom - 1);
        place.TargetTop.ShouldBeLessThan(place.ViewportHeight);
    }

    [Fact]
    public async Task A_refused_save_keeps_the_typed_text_and_the_error_in_the_open_row()
    {
        // Arrange: this row's English has a placeholder, and the typed Polish has none (#1437). The text has no
        // slip, so the save reaches the API, whose refusal this flow checks.
        int gossipId = TranslationRowsSeed.InlineSavePlaceholderGossipId;
        await OpenListAsync(status: null);

        // Act
        await SaveInPlaceAsync(RowWithGossipId(gossipId), gossipId, "Bez znacznika");

        // Assert
        await Page.GetByText("Tłumaczenie musi mieć tyle samo znaczników", new() { Exact = false }).WaitForAsync(LongWait);
        ILocator row = RowWithGossipId(gossipId);
        (await row.Locator("details.inline-edit").GetAttributeAsync("open")).ShouldNotBeNull();
        (await TextBoxOf(row, gossipId).InputValueAsync()).ShouldBe("Bez znacznika");
        (await row.GetAttributeAsync("class")).ShouldBeNull();
        (await BackgroundOfAsync(PolishCellOf(row))).ShouldBe(Transparent);
        new Uri(Page.Url).Fragment.ShouldBe($"#{await row.GetAttributeAsync("id")}");
        ScrollPlace place = await ScrollPlaceOfAsync(row);
        place.ScrollY.ShouldBeGreaterThan(0);
        place.TargetTop.ShouldBeGreaterThanOrEqualTo(place.NavbarBottom - 1);
        place.TargetTop.ShouldBeLessThan(place.ViewportHeight);
    }

    [Fact]
    public async Task A_row_the_save_takes_out_of_the_filter_leaves_a_note_in_its_place()
    {
        // Arrange: a save makes the row a draft, so the "Nieprzetłumaczone" filter drops it. A narrow window,
        // where the navbar's links sit on their own row under the logo.
        await Page.SetViewportSizeAsync(860, 900);
        await OpenListAsync(status: Untranslated);

        // Act
        await SaveInPlaceAsync(RowWithGossipId(18), gossipId: 18, "Już nie czeka");

        // Assert
        string savedRow = await WaitForTheSaveAsync();
        QueryOf(Page.Url)["status"].ShouldBe(Untranslated);
        (await RowWithGossipId(18).CountAsync()).ShouldBe(0);
        ILocator note = Page.Locator($"tr.row-note#saved-{savedRow}");
        (await note.InnerTextAsync()).ShouldContain("Tego wiersza nie ma już na tej stronie listy.");
        (await note.Locator("xpath=preceding-sibling::tr[1]").InnerTextAsync()).ShouldContain("Row 17 of");
        ScrollPlace place = await ScrollPlaceOfAsync(note);
        place.ScrollY.ShouldBeGreaterThan(0);
        place.TargetTop.ShouldBeGreaterThanOrEqualTo(place.NavbarBottom - 1);
        place.TargetTop.ShouldBeLessThan(place.ViewportHeight);
    }

    [Fact]
    public async Task Bulk_approve_still_approves_a_ticked_row_now_that_the_table_is_outside_its_form()
    {
        // Arrange: a saved row is a draft, so the admin can tick it.
        await OpenListAsync(status: null);
        await SaveInPlaceAsync(RowWithGossipId(25), gossipId: 25, "Do zatwierdzenia");
        string savedRow = await WaitForTheSaveAsync();

        // Act
        await Page.Locator($"tr#row-{savedRow}").GetByRole(AriaRole.Checkbox).CheckAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Zatwierdź zaznaczone", Exact = true }).ClickAsync();

        // Assert
        await Page.GetByText("Zatwierdzono 1 tłumaczenie.", new() { Exact = false }).WaitForAsync(LongWait);
        (await Page.Locator($"tr#row-{savedRow} td.col-status").InnerTextAsync()).ShouldContain("Zatwierdzone");
    }

    [Fact]
    public async Task A_save_on_an_approved_row_keeps_it_approved_until_the_change_is_approved()
    {
        // Arrange: an approved row on the first page (#1384, spec 0014).
        await OpenListAsync(status: null);
        await SaveInPlaceAsync(RowWithGossipId(24), gossipId: 24, "Tekst w grze");
        string savedRow = await WaitForTheSaveAsync();
        await Page.Locator($"tr#row-{savedRow}").GetByRole(AriaRole.Checkbox).CheckAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Zatwierdź zaznaczone", Exact = true }).ClickAsync();
        await Page.GetByText("Zatwierdzono 1 tłumaczenie.", new() { Exact = false }).WaitForAsync(LongWait);

        // Act: a save with the same text, which changes nothing (#1589), then a changed one.
        await SaveInPlaceAsync(RowWithGossipId(24), gossipId: 24, "Tekst w grze");
        await WaitForTheSaveAsync();
        string statusAfterTheSameText = await RowWithGossipId(24).Locator("td.col-status").InnerTextAsync();
        statusAfterTheSameText.ShouldContain("Zatwierdzone");
        statusAfterTheSameText.ShouldNotContain("Poprawka czeka");
        await SaveInPlaceAsync(RowWithGossipId(24), gossipId: 24, "Poprawka");
        await WaitForTheSaveAsync();

        // Assert: the row stays approved, and the list shows the text that waits.
        ILocator status = RowWithGossipId(24).Locator("td.col-status");
        (await status.InnerTextAsync()).ShouldContain("Zatwierdzone");
        (await status.InnerTextAsync()).ShouldContain("Poprawka czeka");
        (await RowWithGossipId(24).InnerTextAsync()).ShouldContain("Poprawka");

        // Act: the admin approves the change from the same list.
        await RowWithGossipId(24).GetByRole(AriaRole.Checkbox).CheckAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Zatwierdź zaznaczone", Exact = true }).ClickAsync();

        // Assert
        await Page.GetByText("Zatwierdzono 1 tłumaczenie.", new() { Exact = false }).WaitForAsync(LongWait);
        (await RowWithGossipId(24).Locator("td.col-status").InnerTextAsync()).ShouldNotContain("Poprawka czeka");
    }

    [Fact]
    public async Task A_text_with_a_slip_stops_before_the_save_and_saves_once_it_is_fixed()
    {
        // Arrange: row 20, whose status no flow checks. The full stop and the Enter at the start are slips:
        // the English has neither. The stop draws the typed text again, and the Enter at its start must stay.
        await OpenListAsync(status: null);
        ILocator row = RowWithGossipId(20);
        await SaveInPlaceAsync(row, gossipId: 20, "\nZatrzymane w miejscu.");

        // Act
        await row.Locator(".slip-stop").GetByText(StopLine, new() { Exact = true }).WaitForAsync(LongWait);
        string addressOfTheStop = Page.Url;
        string textOfTheStop = await TextBoxOf(row, 20).InputValueAsync();
        bool openAtTheStop = await row.Locator("details.inline-edit").GetAttributeAsync("open") is not null;
        await TextBoxOf(row, 20).FillAsync("Poprawione w miejscu");
        await row.GetByRole(AriaRole.Button, new() { Name = "Zapisz", Exact = true }).ClickAsync();

        // Assert: the stop saved nothing, and the fixed text went through.
        addressOfTheStop.ShouldNotContain("savedRow=");
        textOfTheStop.ShouldBe("\nZatrzymane w miejscu.");
        openAtTheStop.ShouldBeTrue();
        string savedRow = await WaitForTheSaveAsync();
        (await Page.Locator($"tr#row-{savedRow}").InnerTextAsync()).ShouldContain("Poprawione w miejscu");
    }

    [Fact]
    public async Task Zapisz_mimo_to_saves_a_text_with_a_slip_as_it_stands()
    {
        // Arrange: row 20 again.
        await OpenListAsync(status: null);
        ILocator row = RowWithGossipId(20);
        await SaveInPlaceAsync(row, gossipId: 20, "Zapisane mimo to.");
        await row.Locator(".slip-stop").GetByText(StopLine, new() { Exact = true }).WaitForAsync(LongWait);

        // Act
        await row.GetByRole(AriaRole.Button, new() { Name = "Zapisz mimo to", Exact = true }).ClickAsync();

        // Assert: the note after the save shows the slip as advice.
        string savedRow = await WaitForTheSaveAsync();
        ILocator savedRowLocator = Page.Locator($"tr#row-{savedRow}");
        (await savedRowLocator.InnerTextAsync()).ShouldContain("Zapisane mimo to.");
        (await PolishCellOf(savedRowLocator).Locator(".inline-save-note .translation-slips").InnerTextAsync())
            .ShouldContain("Inny znak na końcu niż w angielskim");
    }

    [Fact]
    public async Task The_list_comes_compressed_and_shows_its_rows()
    {
        // Arrange
        await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        await Fixture.TranslationRows.EnsureSeededAsync(Page, Fixture.FrontendBaseUrl);

        // Act: an address of its own, because the page right after the sign-in comes from another site and
        // stays plain (#1568).
        IResponse? response = await Page.GotoAsync(
            $"{Fixture.FrontendBaseUrl}/translations?search={Fixture.TranslationRows.InlineSaveToken}&pageSize={PageSize}");
        await Page.GetByText("Strona 1 z 2", new() { Exact = true }).WaitForAsync(LongWait);

        // Assert
        (await response.ShouldNotBeNull().HeaderValueAsync("content-encoding")).ShouldBe("br");
        (await Page.Locator("table.data-table tbody tr:not(.row-note)").CountAsync()).ShouldBe(25);
    }

    public TranslationListInlineSaveTests(PlaywrightStackFixture fixture) : base(fixture)
    {
    }

    private static NameValueCollection QueryOf(string url) =>
        HttpUtility.ParseQueryString(new Uri(url).Query);

    private async Task OpenListAsync(string? status)
    {
        await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        await Fixture.TranslationRows.EnsureSeededAsync(Page, Fixture.FrontendBaseUrl);

        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}/translations");
        await Page.GetByLabel("Wyszukaj", new() { Exact = true }).FillAsync(Fixture.TranslationRows.InlineSaveToken);
        if (status is not null)
        {
            await Page.GetByLabel("Status", new() { Exact = true }).SelectOptionAsync(status);
        }

        await Page.GetByLabel("Na stronie", new() { Exact = true }).SelectOptionAsync(PageSize);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Filtruj", Exact = true }).ClickAsync();
        await Page.GetByText("Strona 1 z 2", new() { Exact = true }).WaitForAsync(LongWait);
    }

    /// <summary>The row by its GossipId cell, so a row another flow moved cannot be taken for it.</summary>
    private ILocator RowWithGossipId(int gossipId) =>
        Page.Locator("table.data-table tbody tr:not(.row-note)").Filter(new LocatorFilterOptions
        {
            Has = Page.Locator("td.col-num", new PageLocatorOptions
            {
                HasTextRegex = new Regex(string.Create(CultureInfo.InvariantCulture, $"^{gossipId}$"))
            })
        });

    private static ILocator TextBoxOf(ILocator row, int gossipId) =>
        row.GetByLabel(
            string.Create(
                CultureInfo.InvariantCulture,
                $"Tłumaczenie polskie, FileId {TranslationRowsSeed.InlineSaveFileId}, GossipId {gossipId}"),
            new() { Exact = true });

    private static ILocator PolishCellOf(ILocator row) =>
        row.Locator("td.col-text").Nth(1);

    /// <summary>The cell's own fill: hover paints the row behind it, never the cell.</summary>
    private static Task<string> BackgroundOfAsync(ILocator cell) =>
        cell.EvaluateAsync<string>("cell => getComputedStyle(cell).backgroundColor");

    /// <summary>
    /// What the eye sees at the element's centre. A bounding box ignores the table's sideways scroll and the
    /// navbar over it; a hit test does not.
    /// </summary>
    private static Task<bool> IsOnScreenAsync(ILocator element) =>
        element.EvaluateAsync<bool>(
            """
            element => {
                const box = element.getBoundingClientRect();
                return element.contains(document.elementFromPoint(box.left + box.width / 2, box.top + box.height / 2));
            }
            """);

    private static async Task SaveInPlaceAsync(ILocator row, int gossipId, string text)
    {
        await row.GetByText("Edytuj tutaj", new() { Exact = true }).ClickAsync();
        await TextBoxOf(row, gossipId).FillAsync(text);
        await row.GetByRole(AriaRole.Button, new() { Name = "Zapisz", Exact = true }).ClickAsync();
    }

    /// <summary>The redirect after a good save names the saved row; the confirmation shows once the list is in.</summary>
    private async Task<string> WaitForTheSaveAsync()
    {
        await Page.WaitForURLAsync(url => url.Contains("savedRow=", StringComparison.Ordinal), new() { Timeout = 30_000 });
        await Page.GetByText("Tłumaczenie zapisano.", new() { Exact = false }).First.WaitForAsync(LongWait);
        return QueryOf(Page.Url)["savedRow"].ShouldNotBeNull();
    }

    /// <summary>Where the page stands once it has loaded, so each test can check that it scrolled to the target.</summary>
    private async Task<ScrollPlace> ScrollPlaceOfAsync(ILocator target)
    {
        await Page.WaitForLoadStateAsync(LoadState.Load);
        double scrollY = await Page.EvaluateAsync<double>("() => window.scrollY");
        LocatorBoundingBoxResult box = await target.RequireBoundingBoxAsync();
        LocatorBoundingBoxResult navbar = await Page.Locator("header.nav").RequireBoundingBoxAsync();
        int viewportHeight = Page.ViewportSize.ShouldNotBeNull().Height;
        return new ScrollPlace(scrollY, box.Y, navbar.Y + navbar.Height, viewportHeight);
    }

    /// <summary>All in CSS pixels; the two tops are relative to the window.</summary>
    private sealed record ScrollPlace(double ScrollY, double TargetTop, double NavbarBottom, double ViewportHeight);
}
