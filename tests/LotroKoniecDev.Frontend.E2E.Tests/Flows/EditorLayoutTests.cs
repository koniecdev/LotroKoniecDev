using LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;
using Microsoft.Playwright;
using Shouldly;

namespace LotroKoniecDev.Frontend.E2E.Tests.Flows;

/// <summary>
/// The editor's English and Polish boxes are never further apart than the page's side padding (#1572), and
/// its save row fits a phone (#1585), on a slip stop too (#1571), and with the longest label of the fill button
/// (#1582). The layout is the same for every row, so the flow opens the first seeded row
/// (<see cref="TranslationRowsSeed"/>).
/// </summary>
public sealed class EditorLayoutTests : E2ETestBase
{
    /// <summary>About the size of the largest group on prod, which has 13,682 rows with the same English (#1587).</summary>
    private const int LargestGroupOnProd = 14000;

    /// <summary>No other count of up to five digits makes the fill button's label wider.</summary>
    private const int WidestFillCount = 60000;

    /// <summary>The editor's label for approving the last approved text again (Editor.razor).</summary>
    private const string ApproveAgainLabel = "Zatwierdź ponownie stary tekst";

    private static readonly LocatorWaitForOptions LongWait = new() { Timeout = 30_000 };

    [Fact]
    public async Task English_and_Polish_boxes_side_by_side_are_24_px_apart()
    {
        // Arrange
        await OpenEditorAsync(1920, 1080);

        // Act
        LocatorBoundingBoxResult english = await EditorBoxes().First.RequireBoundingBoxAsync();
        LocatorBoundingBoxResult polish = await EditorBoxes().Last.RequireBoundingBoxAsync();

        // Assert
        (polish.X - (english.X + english.Width)).ShouldBe(24, 1d);
    }

    [Fact]
    public async Task English_and_Polish_boxes_stacked_on_a_phone_are_20_px_apart()
    {
        // Arrange
        await OpenEditorAsync(390, 844);

        // Act
        LocatorBoundingBoxResult english = await EditorBoxes().First.RequireBoundingBoxAsync();
        LocatorBoundingBoxResult polish = await EditorBoxes().Last.RequireBoundingBoxAsync();

        // Assert
        (polish.Y - (english.Y + english.Height)).ShouldBe(20, 1d);
    }

    [Fact]
    public async Task Save_row_on_a_phone_keeps_every_button_inside_the_form_with_its_label_on_one_line()
    {
        // Arrange: "Edytuj" gives the row its place, so all three buttons show.
        await OpenEditorAsync(390, 844);
        ILocator saveForm = Page.Locator("form").Filter(new() { Has = Page.Locator(".editor-save-actions") });

        // Act
        LocatorBoundingBoxResult form = await saveForm.RequireBoundingBoxAsync();
        List<(LocatorBoundingBoxResult Box, int LabelLines)> buttons = [];
        foreach (ILocator button in await saveForm.Locator(".editor-save-actions button").AllAsync())
        {
            buttons.Add((await button.RequireBoundingBoxAsync(), await button.CountTextLinesAsync()));
        }

        // Assert
        buttons.Count.ShouldBe(3);
        foreach ((LocatorBoundingBoxResult box, int labelLines) in buttons)
        {
            box.X.ShouldBeGreaterThanOrEqualTo(form.X - 0.5f);
            (box.X + box.Width).ShouldBeLessThanOrEqualTo(form.X + form.Width + 0.5f);
            labelLines.ShouldBe(1);
        }
    }

    [Fact]
    public async Task Save_stop_on_a_phone_keeps_all_four_buttons_inside_the_form_with_their_labels_on_one_line()
    {
        // Arrange: every seeded English ends with no full stop, so the typed one is a slip and „Zapisz” stops,
        // with „Zapisz mimo to” after „Następny” (spec 0018, "Duties for #1571"). A stop saves nothing.
        await OpenEditorAsync(390, 844);
        await Page.GetByLabel("Tłumaczenie polskie", new() { Exact = true }).FillAsync("Tekst z kropką.");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Zapisz", Exact = true }).ClickAsync();
        await Page.GetByText("Tekst nie jest jeszcze zapisany. Popraw go albo zapisz mimo to.", new() { Exact = true })
            .WaitForAsync(LongWait);
        await Page.WaitForFontsAsync();

        // Act
        (LocatorBoundingBoxResult form, List<(LocatorBoundingBoxResult Box, int LabelLines)> buttons) =
            await MeasureTheSaveRowAsync();

        // Assert
        buttons.Count.ShouldBe(4);
        foreach ((LocatorBoundingBoxResult box, int labelLines) in buttons)
        {
            box.X.ShouldBeGreaterThanOrEqualTo(form.X - 0.5f);
            (box.X + box.Width).ShouldBeLessThanOrEqualTo(form.X + form.Width + 0.5f);
            labelLines.ShouldBe(1);
        }
    }

    [Theory]
    [InlineData(390, LargestGroupOnProd)]
    [InlineData(360, WidestFillCount)]
    public async Task Save_row_on_a_phone_with_the_fill_button_keeps_every_label_on_one_line(int width, int fillCount)
    {
        // Arrange: a row of the seed's fill group shows four buttons. The page gets a five-digit count, which the
        // shared seed cannot hold (#1587).
        await OpenFillGroupRowAsync(width);
        await UseExactTextWidthsAsync();
        await SetTheFillCountAsync(fillCount);

        // Act
        (LocatorBoundingBoxResult form, List<(LocatorBoundingBoxResult Box, int LabelLines)> buttons) =
            await MeasureTheSaveRowAsync();

        // Assert
        buttons.Count.ShouldBe(4);
        foreach ((LocatorBoundingBoxResult box, int labelLines) in buttons)
        {
            box.X.ShouldBeGreaterThanOrEqualTo(form.X - 0.5f);
            (box.X + box.Width).ShouldBeLessThanOrEqualTo(form.X + form.Width + 0.5f);
            labelLines.ShouldBe(1);
        }
    }

    [Theory]
    [InlineData(390, LargestGroupOnProd)]
    [InlineData(360, WidestFillCount)]
    public async Task Fill_slip_stop_on_a_phone_keeps_all_six_buttons_inside_the_form_with_their_labels_on_one_line(int width, int fillCount)
    {
        // Arrange: two spaces in a row are a slip, so the fill stops and adds „Zapisz mimo to” and „Zapisz we
        // wszystkich mimo to”, one stop for both (spec 0019, "Duties for #1571").
        await OpenFillGroupRowAsync(width);
        await Page.GetByLabel("Tłumaczenie polskie", new() { Exact = true }).FillAsync("Włócznia  wojenna");
        await Page.GetByRole(AriaRole.Button, new() { Name = $"Zapisz we wszystkich identycznych ({TranslationRowsSeed.FillGroupRows - 1})", Exact = true })
            .ClickAsync();
        await Page.GetByText("Tekst nie jest jeszcze zapisany. Popraw go albo zapisz mimo to.", new() { Exact = true })
            .WaitForAsync(LongWait);
        await Page.WaitForFontsAsync();
        await UseExactTextWidthsAsync();
        await SetTheFillCountAsync(fillCount);

        // Act
        (LocatorBoundingBoxResult form, List<(LocatorBoundingBoxResult Box, int LabelLines)> buttons) =
            await MeasureTheSaveRowAsync();

        // Assert
        buttons.Count.ShouldBe(6);
        foreach ((LocatorBoundingBoxResult box, int labelLines) in buttons)
        {
            box.X.ShouldBeGreaterThanOrEqualTo(form.X - 0.5f);
            (box.X + box.Width).ShouldBeLessThanOrEqualTo(form.X + form.Width + 0.5f);
            labelLines.ShouldBe(1);
        }
    }

    [Fact]
    public async Task Approve_row_and_panel_head_on_a_phone_keep_every_label_on_one_line()
    {
        // Arrange: a saved text waits, so the admin gets "Zatwierdź" (#1384). The second button, for the last
        // approved text of a "Do ponownego sprawdzenia" row, needs an import after an approval, so its label
        // is set on a copy of the first button, as the fill test sets its count.
        await OpenApproveLayoutRowAsync();
        await Page.GetByLabel("Tłumaczenie polskie", new() { Exact = true }).FillAsync("Tekst do zatwierdzenia");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Zapisz", Exact = true }).ClickAsync();
        await Page.GetByText("Tłumaczenie zapisano.", new() { Exact = true }).WaitForAsync(LongWait);
        await Page.WaitForFontsAsync();
        ILocator approveForm = Page.Locator("form.editor-approve");
        await approveForm.EvaluateAsync(
            "(form, label) => { const copy = form.querySelector('button').cloneNode(); copy.textContent = label; form.appendChild(copy); }",
            ApproveAgainLabel);

        // Act
        LocatorBoundingBoxResult form = await approveForm.RequireBoundingBoxAsync();
        List<(LocatorBoundingBoxResult Box, int LabelLines)> buttons = [];
        foreach (ILocator button in await approveForm.Locator("button").AllAsync())
        {
            buttons.Add((await button.RequireBoundingBoxAsync(), await button.CountTextLinesAsync()));
        }

        ILocator polishHead = Page.Locator(".editor-grid > .panel").Nth(1).Locator(".panel-head");
        int headingLines = await polishHead.Locator("h2").CountTextLinesAsync();
        int asideLines = await polishHead.Locator(".panel-aside").CountTextLinesAsync();

        // Assert
        buttons.Count.ShouldBe(2);
        foreach ((LocatorBoundingBoxResult box, int labelLines) in buttons)
        {
            box.X.ShouldBeGreaterThanOrEqualTo(form.X - 0.5f);
            (box.X + box.Width).ShouldBeLessThanOrEqualTo(form.X + form.Width + 0.5f);
            labelLines.ShouldBe(1);
        }

        headingLines.ShouldBe(1);
        asideLines.ShouldBe(1);
    }

    public EditorLayoutTests(PlaywrightStackFixture fixture) : base(fixture)
    {
    }

    private ILocator EditorBoxes() => Page.Locator(".editor-grid > .panel");

    private ILocator SaveForm() => Page.Locator("form").Filter(new() { Has = Page.Locator(".editor-save-actions") });

    /// <summary>Through the list's search, so the row has its place and all its buttons.</summary>
    private async Task OpenFillGroupRowAsync(int width)
    {
        await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        await Fixture.TranslationRows.EnsureSeededAsync(Page, Fixture.FrontendBaseUrl);

        await Page.SetViewportSizeAsync(width, 844);
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}/translations");
        await Page.GetByLabel("Wyszukaj", new() { Exact = true }).FillAsync(Fixture.TranslationRows.FillLayoutToken);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Filtruj", Exact = true }).ClickAsync();
        await Page.GetByRole(AriaRole.Link, new() { Name = "Edytuj", Exact = true }).First.ClickAsync();
        await Page.GetByLabel("Tłumaczenie polskie", new() { Exact = true }).WaitForAsync(LongWait);
        await Page.WaitForFontsAsync();
    }

    /// <summary>The one row of its own group, so its save changes no other flow's rows, on a 390 px phone.</summary>
    private async Task OpenApproveLayoutRowAsync()
    {
        await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        await Fixture.TranslationRows.EnsureSeededAsync(Page, Fixture.FrontendBaseUrl);

        await Page.SetViewportSizeAsync(390, 844);
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}/translations");
        await Page.GetByLabel("Wyszukaj", new() { Exact = true }).FillAsync(Fixture.TranslationRows.ApproveLayoutToken);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Filtruj", Exact = true }).ClickAsync();
        await Page.GetByRole(AriaRole.Link, new() { Name = "Edytuj", Exact = true }).First.ClickAsync();
        await Page.GetByLabel("Tłumaczenie polskie", new() { Exact = true }).WaitForAsync(LongWait);
        await Page.WaitForFontsAsync();
    }

    /// <summary>
    /// The suite's Chromium rounds the width of each letter to whole pixels, so it draws the fill button's label
    /// about 13 px wider than a phone does. A new page load drops this style.
    /// </summary>
    private Task UseExactTextWidthsAsync() =>
        Page.AddStyleTagAsync(new() { Content = "button { text-rendering: geometricPrecision }" });

    private Task SetTheFillCountAsync(int count) =>
        SaveForm().Locator("button[value='fill']").EvaluateAsync(
            "(button, count) => button.textContent = `Zapisz we wszystkich identycznych (${count})`", count);

    private async Task<(LocatorBoundingBoxResult Form, List<(LocatorBoundingBoxResult Box, int LabelLines)> Buttons)>
        MeasureTheSaveRowAsync()
    {
        LocatorBoundingBoxResult form = await SaveForm().RequireBoundingBoxAsync();
        List<(LocatorBoundingBoxResult Box, int LabelLines)> buttons = [];
        foreach (ILocator button in await SaveForm().Locator(".editor-save-actions button").AllAsync())
        {
            buttons.Add((await button.RequireBoundingBoxAsync(), await button.CountTextLinesAsync()));
        }

        return (form, buttons);
    }

    private async Task OpenEditorAsync(int width, int height)
    {
        await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        await Fixture.TranslationRows.EnsureSeededAsync(Page, Fixture.FrontendBaseUrl);

        await Page.SetViewportSizeAsync(width, height);
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}/translations");
        await Page.GetByRole(AriaRole.Link, new() { Name = "Edytuj", Exact = true }).First.ClickAsync();
        await Page.GetByLabel("Tłumaczenie polskie", new() { Exact = true }).WaitForAsync(LongWait);
        await Page.WaitForFontsAsync();
    }
}
