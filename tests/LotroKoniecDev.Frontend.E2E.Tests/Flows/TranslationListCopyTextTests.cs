using System.Globalization;
using System.Text.RegularExpressions;
using LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;
using Microsoft.Playwright;
using Shouldly;

namespace LotroKoniecDev.Frontend.E2E.Tests.Flows;

/// <summary>
/// #1683: one click copies the English of a row. Only a browser runs the script that shows the buttons, and
/// the website sends its real CSP here, so a blocked script fails these flows. The rows come from the shared
/// seed (<see cref="TranslationRowsSeed"/>). A visible button keeps its <c>hidden</c> attribute, so the flows
/// look for it by its role. The page's clock stands still after the list is open: the label stays until a
/// flow moves the time.
/// </summary>
public sealed class TranslationListCopyTextTests : E2ETestBase
{
    private const string PageSize = "25";
    private const string CopyButtonName = "Kopiuj tekst angielski";
    private const string CopiedLabel = "Skopiowano";
    private const string RefusedLabel = "Nie udało się skopiować";
    private const int LabelMilliseconds = 2_000;

    /// <summary>How long after the answer a screen reader gets the text.</summary>
    private const int AnnouncementMilliseconds = 100;

    /// <summary>The computed background of an element with no fill of its own.</summary>
    private const string Transparent = "rgba(0, 0, 0, 0)";

    /// <summary>The browser's contexts share one clipboard, so each flow first puts its own text there.</summary>
    private const string EarlierClipboardText = "Tekst sprzed kliknięcia";

    private static readonly string[] ClipboardPermissions = ["clipboard-read", "clipboard-write"];

    private static readonly LocatorWaitForOptions LongWait = new() { Timeout = 30_000 };

    private ILocator CopyButtons =>
        Page.GetByRole(AriaRole.Button, new() { Name = CopyButtonName, Exact = true });

    private ILocator Label => Page.Locator(".copy-text-note");

    private ILocator StatusRegion => Page.Locator("[data-copy-text-status]");

    [Fact]
    public async Task One_click_copies_the_English_character_for_character()
    {
        // Arrange
        await OpenListAsync();
        await PutTheEarlierTextOnTheClipboardAsync();

        // Act
        string copied = await CopyRowAsync(TranslationRowsSeed.CopyTextGossipId);

        // Assert
        copied.ShouldBe(Fixture.TranslationRows.CopyTextEnglish);
    }

    [Fact]
    public async Task The_script_works_under_the_websites_own_CSP()
    {
        // Arrange
        IResponse list = await OpenListAsync();
        await PutTheEarlierTextOnTheClipboardAsync();

        // Act
        await CopyRowAsync(1);

        // Assert: the header first, because with no CSP at all there is no violation either.
        (await list.HeaderValueAsync("content-security-policy")).ShouldNotBeNull().ShouldContain("script-src 'self';");
        CspViolations.ShouldBeEmpty();
    }

    [Fact]
    public async Task After_a_copy_the_label_and_the_screen_reader_text_show_until_two_seconds_have_passed()
    {
        // Arrange
        await OpenListAsync();
        await PutTheEarlierTextOnTheClipboardAsync();

        // Act
        await CopyRowAsync(1);
        await Page.Clock.RunForAsync(AnnouncementMilliseconds);
        string shown = await Label.InnerTextAsync();
        string? announced = await StatusRegion.TextContentAsync();
        await Page.Clock.RunForAsync(LabelMilliseconds - AnnouncementMilliseconds - 1);
        int labelsJustBeforeTheEnd = await Label.CountAsync();
        await Page.Clock.RunForAsync(1);

        // Assert
        shown.ShouldBe(CopiedLabel);
        announced.ShouldBe(CopiedLabel);
        labelsJustBeforeTheEnd.ShouldBe(1);
        (await Label.CountAsync()).ShouldBe(0);
        (await StatusRegion.TextContentAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task After_the_next_page_and_Back_every_button_copies_its_own_row()
    {
        // Arrange: Blazor changes both pages in place, so the mark on the window stays.
        await OpenListAsync();
        await PutTheEarlierTextOnTheClipboardAsync();
        await Page.EvaluateAsync("() => { window.sameDocument = true; }");

        // Act
        await Page.Locator("nav.pager a[rel=next]").ClickAsync();
        await Page.GetByText("Strona 2 z 2", new() { Exact = true }).WaitForAsync(LongWait);
        int buttonsOnTheNextPage = await CopyButtons.CountAsync();
        string copiedOnTheNextPage = await CopyRowAsync(27);
        await Page.GoBackAsync();
        await Page.GetByText("Strona 1 z 2", new() { Exact = true }).WaitForAsync(LongWait);
        int buttonsAfterBack = await CopyButtons.CountAsync();
        string copiedAfterBack = await CopyRowAsync(3);

        // Assert
        (await Page.EvaluateAsync<bool>("() => window.sameDocument === true")).ShouldBeTrue();
        buttonsOnTheNextPage.ShouldBe(TranslationRowsSeed.RowsPerFlow - 25);
        copiedOnTheNextPage.ShouldBe($"Row 27 of {Fixture.TranslationRows.CopyTextToken}");
        buttonsAfterBack.ShouldBe(25);
        copiedAfterBack.ShouldBe($"Row 03 of {Fixture.TranslationRows.CopyTextToken}");
    }

    [Fact]
    public async Task A_second_click_moves_the_label_to_its_own_row_for_the_full_time()
    {
        // Arrange
        await OpenListAsync();
        await PutTheEarlierTextOnTheClipboardAsync();
        await CopyRowAsync(1);
        await Page.Clock.RunForAsync(LabelMilliseconds / 2);

        // Act
        await CopyRowAsync(3);
        int labelsAfterTheSecondClick = await Label.CountAsync();
        await Page.Clock.RunForAsync(LabelMilliseconds - 1);
        int labelsInTheSecondRow = await RowWithGossipId(3).Locator(".copy-text-note").CountAsync();
        await Page.Clock.RunForAsync(1);

        // Assert
        labelsAfterTheSecondClick.ShouldBe(1);
        labelsInTheSecondRow.ShouldBe(1);
        (await Label.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task A_second_copy_leaves_the_screen_reader_text_empty_long_enough_to_be_read_again()
    {
        // Arrange: a screen reader can skip the same words when the region was empty for a few milliseconds only.
        await OpenListAsync();
        await PutTheEarlierTextOnTheClipboardAsync();
        await CopyRowAsync(1);
        await Page.Clock.RunForAsync(AnnouncementMilliseconds);
        string? afterTheFirstCopy = await StatusRegion.TextContentAsync();

        // Act
        await CopyRowAsync(3);
        await Page.Clock.RunForAsync(AnnouncementMilliseconds - 1);
        string? rightAfterTheSecondCopy = await StatusRegion.TextContentAsync();
        await Page.Clock.RunForAsync(1);

        // Assert
        afterTheFirstCopy.ShouldBe(CopiedLabel);
        rightAfterTheSecondCopy.ShouldBeNullOrEmpty();
        (await StatusRegion.TextContentAsync()).ShouldBe(CopiedLabel);
    }

    [Fact]
    public async Task A_second_click_takes_the_first_answer_away_before_the_browser_answers()
    {
        // Arrange: the browser never answers the second copy here.
        await OpenListAsync();
        await PutTheEarlierTextOnTheClipboardAsync();
        await CopyRowAsync(1);
        await Page.Clock.RunForAsync(AnnouncementMilliseconds);
        await Page.EvaluateAsync("() => { navigator.clipboard.writeText = () => new Promise(() => {}); }");

        // Act
        await CopyButtonOf(1).ClickAsync();

        // Assert
        (await StatusRegion.TextContentAsync()).ShouldBeEmpty();
        (await Label.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Leaving_the_list_while_the_label_shows_causes_no_error()
    {
        // Arrange: the home page has neither the label nor the region the script writes to.
        List<string> errors = [];
        Page.PageError += (_, error) => errors.Add(error);
        await OpenListAsync();
        await PutTheEarlierTextOnTheClipboardAsync();
        await CopyRowAsync(1);

        // Act
        await Page.GetByRole(AriaRole.Link, new() { Name = "Start", Exact = true }).ClickAsync();
        await Page.WaitForURLAsync(url => new Uri(url).AbsolutePath == "/");
        await StatusRegion.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Detached, Timeout = 30_000 });
        await Page.Clock.RunForAsync(LabelMilliseconds);

        // Assert
        (await Label.CountAsync()).ShouldBe(0);
        errors.ShouldBeEmpty();
    }

    [Fact]
    public async Task Without_the_script_file_the_list_shows_its_rows_and_no_button()
    {
        // Arrange
        int blockedRequests = 0;
        await Page.RouteAsync(new Regex(@"/js/copy-text\.[^/]*js$"), async route =>
        {
            Interlocked.Increment(ref blockedRequests);
            await route.AbortAsync();
        });

        // Act
        await OpenListAsync();

        // Assert
        blockedRequests.ShouldBeGreaterThan(0);
        (await RowWithGossipId(TranslationRowsSeed.CopyTextGossipId).IsVisibleAsync()).ShouldBeTrue();
        (await Page.Locator("[data-copy-text]").CountAsync()).ShouldBe(25);
        (await CopyButtons.CountAsync()).ShouldBe(0);
        (await Page.Locator("[data-copy-text]").First.IsVisibleAsync()).ShouldBeFalse();
    }

    [Theory]
    [InlineData("delete Navigator.prototype.clipboard;")]
    [InlineData("delete Document.prototype.adoptedStyleSheets;")]
    public async Task A_browser_that_cannot_copy_or_show_the_button_gets_the_list_with_no_button_and_no_error(string missingFeature)
    {
        // Arrange: a page over plain HTTP has no clipboard, and Safari before 16.4 has no style sheets from a script.
        List<string> errors = [];
        Page.PageError += (_, error) => errors.Add(error);
        await Page.AddInitScriptAsync(missingFeature);

        // Act
        await OpenListAsync();

        // Assert
        (await Page.Locator("[data-copy-text]").CountAsync()).ShouldBe(25);
        (await CopyButtons.CountAsync()).ShouldBe(0);
        errors.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_copy_the_browser_refuses_says_so_and_leaves_the_clipboard_alone()
    {
        // Arrange: Chromium refuses the clipboard to a page with no permission for it.
        await OpenListAsync();
        await PutTheEarlierTextOnTheClipboardAsync();
        await Context.ClearPermissionsAsync();

        // Act
        await CopyButtonOf(TranslationRowsSeed.CopyTextGossipId).ClickAsync();
        await Label.WaitForAsync(LongWait);
        await Page.Clock.RunForAsync(AnnouncementMilliseconds);

        // Assert
        (await Label.AllInnerTextsAsync()).ShouldBe([RefusedLabel]);
        (await StatusRegion.TextContentAsync()).ShouldBe(RefusedLabel);
        await Context.GrantPermissionsAsync(ClipboardPermissions);
        (await ReadClipboardAsync()).ShouldBe(EarlierClipboardText);
    }

    [Theory]
    [InlineData(1366, 0)]
    [InlineData(390, 0)]
    [InlineData(390, 180)]
    public async Task The_label_is_whole_and_moves_nothing_in_the_first_row(int width, int scrolledSideways)
    {
        // Arrange: the longer label, in the row right under the table's header. On a phone the table scrolls
        // sideways.
        await Page.SetViewportSizeAsync(width, 900);
        await OpenListAsync();
        await Context.ClearPermissionsAsync();
        await Page.Locator(".table-wrap").EvaluateAsync("(wrap, left) => { wrap.scrollLeft = left; }", scrolledSideways);
        double[] sizesBefore = await TableSizesAsync();

        // Act
        await CopyButtonOf(1).ClickAsync();
        await Label.WaitForAsync(LongWait);
        double[] sizesAfter = await TableSizesAsync();
        bool whole = await LabelIsWholeAsync();

        // Assert
        (await Label.InnerTextAsync()).ShouldBe(RefusedLabel);
        whole.ShouldBeTrue();
        sizesAfter.ShouldBe(sizesBefore);
    }

    [Theory]
    [InlineData(1366)]
    [InlineData(320)]
    public async Task The_label_stands_right_above_the_icon_with_the_right_edges_in_line(int width)
    {
        // Arrange: the longer label. On a small phone the screen ends close to the icon, and a label that breaks
        // into lines there misses its place.
        await Page.SetViewportSizeAsync(width, 900);
        await OpenListAsync();
        await Context.ClearPermissionsAsync();

        // Act
        await CopyButtonOf(1).ClickAsync();
        await Label.WaitForAsync(LongWait);
        double[] distances = await Label.EvaluateAsync<double[]>(
            """
            label => {
                const box = label.getBoundingClientRect();
                const icon = label.closest('[data-copy-text]').getBoundingClientRect();
                return [icon.top - box.bottom, icon.right - box.right];
            }
            """);

        // Assert
        double gapAboveTheIcon = distances[0];
        double rightEdgesApart = distances[1];
        (await Label.InnerTextAsync()).ShouldBe(RefusedLabel);
        gapAboveTheIcon.ShouldBeInRange(0, 8);
        rightEdgesApart.ShouldBe(0, 1);
    }

    [Theory]
    [InlineData(390, "() => { document.querySelector('.table-wrap').scrollLeft += 20; }")]
    [InlineData(1366, "() => { window.scrollBy({ top: 40, behavior: 'instant' }); }")]
    public async Task The_label_follows_its_icon_when_the_table_or_the_page_scrolls(int width, string scroll)
    {
        // Arrange
        await Page.SetViewportSizeAsync(width, 900);
        await OpenListAsync();
        await PutTheEarlierTextOnTheClipboardAsync();
        await CopyRowAsync(3);
        LocatorBoundingBoxResult iconBefore = await CopyButtonOf(3).RequireBoundingBoxAsync();

        // Act
        await Page.EvaluateAsync(scroll);

        // Assert
        await WaitForTheLabelAboveItsIconAsync();
        (await CopyButtonOf(3).RequireBoundingBoxAsync()).ShouldNotBe(iconBefore);
    }

    [Fact]
    public async Task The_label_follows_its_icon_when_the_window_changes_its_size()
    {
        // Arrange
        await OpenListAsync();
        await PutTheEarlierTextOnTheClipboardAsync();
        await CopyRowAsync(3);
        LocatorBoundingBoxResult iconBefore = await CopyButtonOf(3).RequireBoundingBoxAsync();

        // Act
        await Page.SetViewportSizeAsync(800, 900);

        // Assert
        await WaitForTheLabelAboveItsIconAsync();
        (await CopyButtonOf(3).RequireBoundingBoxAsync()).ShouldNotBe(iconBefore);
    }

    [Fact]
    public async Task On_a_phone_the_label_is_whole_when_the_icon_stands_at_the_left_edge_of_the_table()
    {
        // Arrange: the longer label is wider than the space on the left of the icon. A short English keeps the
        // icon on its line, so the start of the cell has left the screen when the icon reaches the edge.
        await Page.SetViewportSizeAsync(390, 900);
        await OpenListAsync();
        await Context.ClearPermissionsAsync();
        double iconToTheTableEdge = await CopyButtonOf(1).EvaluateAsync<double>(
            """
            button => {
                button.parentElement.querySelector('[data-copy-source]').textContent = 'A sword';
                const table = button.closest('.table-wrap');
                const distance = () => button.getBoundingClientRect().left - table.getBoundingClientRect().left;
                table.scrollLeft = distance() - 8;
                return distance();
            }
            """);

        // Act
        await CopyButtonOf(1).ClickAsync();
        await Label.WaitForAsync(LongWait);

        // Assert
        iconToTheTableEdge.ShouldBeInRange(0, 9);
        (await Label.InnerTextAsync()).ShouldBe(RefusedLabel);
        (await LabelIsWholeAsync()).ShouldBeTrue();
    }

    [Fact]
    public async Task The_label_of_a_row_right_under_the_top_bar_is_whole()
    {
        // Arrange
        await OpenListAsync();
        await PutTheEarlierTextOnTheClipboardAsync();
        double[] icon = await CopyButtonOf(5).EvaluateAsync<double[]>(
            """
            button => {
                const barBottom = () => document.querySelector('header.nav').getBoundingClientRect().bottom;
                window.scrollBy({ top: button.getBoundingClientRect().top - barBottom() - 2, behavior: 'instant' });
                const box = button.getBoundingClientRect();
                return [box.left + box.width / 2, box.top + box.height / 2, box.top - barBottom()];
            }
            """);

        // Act: the mouse, because a click on a locator first scrolls a covered row away from the bar.
        await Page.Mouse.ClickAsync((float)icon[0], (float)icon[1]);
        await Label.WaitForAsync(LongWait);

        // Assert
        double iconUnderTheBar = icon[2];
        iconUnderTheBar.ShouldBeInRange(0, 4);
        (await LabelIsWholeAsync()).ShouldBeTrue();
    }

    [Fact]
    public async Task The_icon_is_drawn()
    {
        // Arrange: the button has no text, so without its style there is nothing to see or to aim at.
        await OpenListAsync();

        // Act
        string[] icon = await CopyButtonOf(1).EvaluateAsync<string[]>(
            """
            button => {
                const style = getComputedStyle(button, '::before');
                return [style.width, style.height, style.maskImage, style.backgroundColor];
            }
            """);

        // Assert
        icon[0].ShouldBe("16px");
        icon[1].ShouldBe("16px");
        icon[2].ShouldStartWith("url(\"data:image/svg+xml");
        icon[3].ShouldNotBe(Transparent);
    }

    [Fact]
    public async Task The_icon_stays_visible_when_the_system_forces_its_own_colours()
    {
        // Arrange: Windows high contrast. It paints a background with the page's own colour, and the icon is one.
        await OpenListAsync();
        await Page.EmulateMediaAsync(new PageEmulateMediaOptions { ForcedColors = ForcedColors.Active });

        // Act
        string[] colours = await CopyButtonOf(1).EvaluateAsync<string[]>(
            """
            button => {
                const page = document.createElement('span');
                page.style.color = 'Canvas';
                document.body.append(page);
                return [getComputedStyle(button, '::before').backgroundColor, getComputedStyle(page).color];
            }
            """);

        // Assert
        (await Page.EvaluateAsync<bool>("() => matchMedia('(forced-colors: active)').matches")).ShouldBeTrue();
        colours[0].ShouldNotBe(colours[1]);
    }

    public TranslationListCopyTextTests(PlaywrightStackFixture fixture) : base(fixture)
    {
    }

    /// <summary>The row by its GossipId cell, as the list's other flows find it.</summary>
    private ILocator RowWithGossipId(int gossipId) =>
        Page.Locator("table.data-table tbody tr:not(.row-note)").Filter(new LocatorFilterOptions
        {
            Has = Page.Locator("td.col-num", new PageLocatorOptions
            {
                HasTextRegex = new Regex(string.Create(CultureInfo.InvariantCulture, $"^{gossipId}$"))
            })
        });

    private ILocator CopyButtonOf(int gossipId) =>
        RowWithGossipId(gossipId).GetByRole(AriaRole.Button, new() { Name = CopyButtonName, Exact = true });

    /// <summary>The answer is the list's own page, so a flow can check its headers.</summary>
    private async Task<IResponse> OpenListAsync()
    {
        await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        await Fixture.TranslationRows.EnsureSeededAsync(Page, Fixture.FrontendBaseUrl);

        IResponse? list = await Page.GotoAsync($"{Fixture.FrontendBaseUrl}/translations");
        await Page.GetByLabel("Wyszukaj", new() { Exact = true }).FillAsync(Fixture.TranslationRows.CopyTextToken);
        await Page.GetByLabel("Na stronie", new() { Exact = true }).SelectOptionAsync(PageSize);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Filtruj", Exact = true }).ClickAsync();
        await Page.GetByText("Strona 1 z 2", new() { Exact = true }).WaitForAsync(LongWait);
        await Page.WaitForLoadStateAsync(LoadState.Load);
        await Page.Clock.InstallAsync();
        await Page.Clock.PauseAtAsync(DateTime.UtcNow.AddMinutes(1));
        return list.ShouldNotBeNull();
    }

    private async Task PutTheEarlierTextOnTheClipboardAsync()
    {
        await Context.GrantPermissionsAsync(ClipboardPermissions);
        await Page.EvaluateAsync("text => navigator.clipboard.writeText(text)", EarlierClipboardText);
    }

    private Task<string> ReadClipboardAsync() =>
        Page.EvaluateAsync<string>("() => navigator.clipboard.readText()");

    private async Task<string> CopyRowAsync(int gossipId)
    {
        await CopyButtonOf(gossipId).ClickAsync();
        await RowWithGossipId(gossipId).Locator(".copy-text-note").WaitForAsync(LongWait);
        return await ReadClipboardAsync();
    }

    /// <summary>
    /// What the eye sees at the middle of each side of the label, so an edge that cuts it or a bar over it
    /// counts. The label lets clicks through, and a hit test would skip it.
    /// </summary>
    private Task<bool> LabelIsWholeAsync() =>
        Label.EvaluateAsync<bool>(
            """
            label => {
                label.style.pointerEvents = 'auto';
                const box = label.getBoundingClientRect();
                const x = box.left + box.width / 2;
                const y = box.top + box.height / 2;
                return [[box.left + 2, y], [box.right - 2, y], [x, box.top + 2], [x, box.bottom - 2]]
                    .every(([left, top]) => document.elementFromPoint(left, top) === label);
            }
            """);

    /// <summary>The label moves in the event after the change, so a flow that moved the icon waits for it.</summary>
    private Task WaitForTheLabelAboveItsIconAsync() =>
        Page.WaitForFunctionAsync(
            """
            () => {
                const label = document.querySelector('.copy-text-note');
                const box = label.getBoundingClientRect();
                const icon = label.closest('[data-copy-text]').getBoundingClientRect();
                const gap = icon.top - box.bottom;
                return gap >= 0 && gap <= 8 && Math.abs(icon.right - box.right) <= 1;
            }
            """);

    /// <summary>The first row's height, and how wide the content of the table's frame is.</summary>
    private Task<double[]> TableSizesAsync() =>
        Page.Locator(".table-wrap").EvaluateAsync<double[]>(
            "wrap => [wrap.querySelector('tbody tr').getBoundingClientRect().height, wrap.scrollWidth, wrap.scrollHeight]");
}
