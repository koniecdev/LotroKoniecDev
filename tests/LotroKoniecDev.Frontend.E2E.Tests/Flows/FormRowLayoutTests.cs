using LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;
using Microsoft.Playwright;
using Shouldly;

namespace LotroKoniecDev.Frontend.E2E.Tests.Flows;

/// <summary>
/// The fields and the buttons of one form row are equally tall and start level, also with a hint under a field
/// (#1935). On a phone the fields stack, each with its own hint. <see cref="TranslationsFilterLayoutTests"/> checks
/// the filter of the translation list, and <see cref="ActionRowLayoutTests"/> the two buttons of the e-mail change form.
/// </summary>
public sealed class FormRowLayoutTests : E2ETestBase
{
    private const int PhoneWidth = 390;

    /// <summary>Half of the smallest step a wrong height made, 1.06 px in a delete question.</summary>
    private const double Tolerance = 0.5;

    private static readonly int[] DesktopWidths = [1280, 1920];

    private static readonly LocatorWaitForOptions LongWait = new() { Timeout = 30_000 };

    [Theory]
    [InlineData("/glossary", "form.filter", 2)]
    [InlineData("/glossary", ".form-row:has(#terms-file)", 2)]
    [InlineData("/catalog", "form.filter", 2)]
    [InlineData("/catalog?kind=Quest", "form.filter", 6)]
    [InlineData("/import-export", ".form-row:has(#export-file)", 3)]
    [InlineData("/game-versions", ".form-row:has(#new-version)", 2)]
    public async Task Fields_and_buttons_of_one_row_are_level_on_a_wide_screen(string path, string row, int controlCount)
    {
        // Arrange: the import form needs a registered version.
        await SignInAsync();
        await Fixture.TranslationRows.EnsureSeededAsync(Page, Fixture.FrontendBaseUrl);
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}{path}");
        await Page.Locator(row).WaitForAsync(LongWait);

        // Act
        List<List<LocatorBoundingBoxResult>> rows = await MeasureOnWideScreensAsync(Page.Locator(row));

        // Assert
        foreach (List<LocatorBoundingBoxResult> controls in rows)
        {
            controls.Count.ShouldBe(controlCount);
            controls.ShouldAllBe(control => Math.Abs(control.Y - controls[0].Y) <= Tolerance);
            controls.ShouldAllBe(control => Math.Abs(control.Height - controls[0].Height) <= Tolerance);
        }
    }

    [Fact]
    public async Task The_two_fields_of_a_new_term_are_level_on_a_wide_screen()
    {
        // Arrange
        await SignInAsync();
        await OpenTheAddFormAsync();

        // Act
        List<List<LocatorBoundingBoxResult>> rows = await MeasureOnWideScreensAsync(
            Page.Locator(".form-row:has(#new-english)"));

        // Assert
        foreach (List<LocatorBoundingBoxResult> fields in rows)
        {
            fields.Count.ShouldBe(2);
            fields[1].Y.ShouldBe(fields[0].Y, Tolerance);
            fields[1].Height.ShouldBe(fields[0].Height, Tolerance);
        }
    }

    [Fact]
    public async Task The_two_fields_of_a_changed_term_are_level_on_a_wide_screen()
    {
        // Arrange
        await SignInAsync();
        await OpenARowOfANewTermAsync("Zmień", ".glossary-edit");

        // Act
        List<List<LocatorBoundingBoxResult>> rows = await MeasureOnWideScreensAsync(
            Page.Locator(".form-row:has(#edit-english)"));

        // Assert
        foreach (List<LocatorBoundingBoxResult> fields in rows)
        {
            fields.Count.ShouldBe(2);
            fields[1].Y.ShouldBe(fields[0].Y, Tolerance);
            fields[1].Height.ShouldBe(fields[0].Height, Tolerance);
        }
    }

    [Fact]
    public async Task The_button_and_the_link_of_a_delete_question_are_level()
    {
        // Arrange
        await SignInAsync();
        await OpenARowOfANewTermAsync("Usuń", ".version-delete-confirm");

        // Act
        List<List<LocatorBoundingBoxResult>> rows = await MeasureOnWideScreensAsync(Page.Locator(".version-delete-confirm"));

        // Assert
        foreach (List<LocatorBoundingBoxResult> buttons in rows)
        {
            buttons.Count.ShouldBe(2);
            buttons[1].Y.ShouldBe(buttons[0].Y, Tolerance);
            buttons[1].Height.ShouldBe(buttons[0].Height, Tolerance);
        }
    }

    [Fact]
    public async Task The_form_for_a_wrong_version_number_is_level_inside_its_table()
    {
        // Arrange: the letters of a table are smaller than the ones of a form.
        await SignInAsync();
        await Fixture.TranslationRows.EnsureSeededAsync(Page, Fixture.FrontendBaseUrl);
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}/game-versions");
        await Page.GetByRole(AriaRole.Link, new() { Name = "Popraw numer", Exact = true }).First.ClickAsync();
        await Page.Locator(".version-renumber").WaitForAsync(LongWait);

        // Act
        List<List<LocatorBoundingBoxResult>> rows = await MeasureOnWideScreensAsync(Page.Locator(".version-renumber"));

        // Assert
        foreach (List<LocatorBoundingBoxResult> controls in rows)
        {
            controls.Count.ShouldBe(3);
            controls.ShouldAllBe(control => Math.Abs(control.Y - controls[0].Y) <= Tolerance);
            controls.ShouldAllBe(control => Math.Abs(control.Height - controls[0].Height) <= Tolerance);
        }
    }

    [Fact]
    public async Task On_a_phone_the_fields_of_a_new_term_stack_with_the_hint_under_its_own_field()
    {
        // Arrange
        await SignInAsync();
        await OpenTheAddFormAsync();

        // Act
        await ShowAtWidthAsync(PhoneWidth);
        LocatorBoundingBoxResult english = await Page.Locator("#new-english").RequireBoundingBoxAsync();
        LocatorBoundingBoxResult hint = await Page.Locator("#new-english-hint").RequireBoundingBoxAsync();
        LocatorBoundingBoxResult polish = await Page.Locator("#new-polish").RequireBoundingBoxAsync();

        // Assert
        hint.Y.ShouldBeGreaterThanOrEqualTo(english.Y + english.Height);
        polish.Y.ShouldBeGreaterThanOrEqualTo(hint.Y + hint.Height);
        polish.X.ShouldBe(english.X, Tolerance);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task On_a_phone_the_fields_of_a_changed_term_stack_in_the_visible_part_of_the_table(bool scrolledToTheActions)
    {
        // Arrange: the table is wider than a phone, and „Zmień” stands at its far end.
        await SignInAsync();
        await OpenARowOfANewTermAsync("Zmień", ".glossary-edit");
        await ShowAtWidthAsync(PhoneWidth);
        ILocator table = Page.Locator(".table-wrap:has(.glossary-edit)");

        // Act
        float scrolledBy = await table.EvaluateAsync<float>(
            "(box, toTheEnd) => { box.scrollLeft = toTheEnd ? box.scrollWidth : 0; return box.scrollLeft; }",
            scrolledToTheActions);
        LocatorBoundingBoxResult box = await table.RequireBoundingBoxAsync();
        LocatorBoundingBoxResult english = await Page.Locator("#edit-english").RequireBoundingBoxAsync();
        LocatorBoundingBoxResult hint = await Page.Locator("#edit-english-hint").RequireBoundingBoxAsync();
        LocatorBoundingBoxResult polish = await Page.Locator("#edit-polish").RequireBoundingBoxAsync();

        // Assert
        (scrolledBy > 0).ShouldBe(scrolledToTheActions);
        hint.Y.ShouldBeGreaterThanOrEqualTo(english.Y + english.Height);
        polish.Y.ShouldBeGreaterThanOrEqualTo(hint.Y + hint.Height);
        foreach (LocatorBoundingBoxResult field in new[] { english, polish })
        {
            field.X.ShouldBeGreaterThanOrEqualTo(box.X);
            (field.X + field.Width).ShouldBeLessThanOrEqualTo(box.X + box.Width);
        }
    }

    [Theory]
    [InlineData(PhoneWidth)]
    // The widest window where the buttons take a line of their own.
    [InlineData(880)]
    public async Task On_a_narrow_screen_the_button_of_the_terms_file_stands_right_under_the_hint(int width)
    {
        // Arrange
        await SignInAsync();
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}/glossary");
        await Page.Locator("#terms-file").WaitForAsync(LongWait);

        // Act
        await ShowAtWidthAsync(width);
        LocatorBoundingBoxResult file = await Page.Locator("#terms-file").RequireBoundingBoxAsync();
        LocatorBoundingBoxResult hint = await Page.Locator("#terms-file-hint").RequireBoundingBoxAsync();
        LocatorBoundingBoxResult button = await Page.GetByRole(AriaRole.Button, new() { Name = "Wczytaj", Exact = true })
            .RequireBoundingBoxAsync();

        // Assert: 14 px is the gap of the row.
        hint.Y.ShouldBeGreaterThanOrEqualTo(file.Y + file.Height);
        button.Y.ShouldBe(hint.Y + hint.Height + 14, Tolerance);
    }

    public FormRowLayoutTests(PlaywrightStackFixture fixture) : base(fixture)
    {
    }

    private Task SignInAsync() => AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);

    private async Task OpenTheAddFormAsync()
    {
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}/glossary");
        await Page.Locator("details.glossary-add > summary").ClickAsync();
        await Page.Locator("#new-english").WaitForAsync(LongWait);
    }

    /// <summary>
    /// The term is new in every test, because the API refuses a pair it already has. No seeded English holds it, so it
    /// starts no warning in another flow.
    /// </summary>
    private async Task OpenARowOfANewTermAsync(string action, string openedRow)
    {
        string term = $"frmrw{Guid.NewGuid():N}"[..13];
        await OpenTheAddFormAsync();
        await Page.Locator("#new-english").FillAsync(term);
        await Page.Locator("#new-polish").FillAsync("Wiersz");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Dodaj termin", Exact = true }).ClickAsync();
        await Page.GetByText("Dodano termin.", new() { Exact = true }).WaitForAsync(LongWait);
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}/glossary?search={term}");
        await Page.GetByRole(AriaRole.Link, new() { Name = action, Exact = true }).ClickAsync();
        await Page.Locator(openedRow).WaitForAsync(LongWait);
    }

    private async Task ShowAtWidthAsync(int width)
    {
        await Page.SetViewportSizeAsync(width, 844);
        await Page.WaitForFontsAsync();
    }

    /// <summary>The fields and the buttons of the row, in the order of the page, at each desktop width.</summary>
    private async Task<List<List<LocatorBoundingBoxResult>>> MeasureOnWideScreensAsync(ILocator row)
    {
        List<List<LocatorBoundingBoxResult>> widths = [];
        foreach (int width in DesktopWidths)
        {
            await Page.SetViewportSizeAsync(width, 900);
            await Page.WaitForFontsAsync();
            List<LocatorBoundingBoxResult> controls = [];
            foreach (ILocator control in await row.Locator("input:not([type=hidden], [type=checkbox]), select, .btn").AllAsync())
            {
                controls.Add(await control.RequireBoundingBoxAsync());
            }

            widths.Add(controls);
        }

        return widths;
    }
}
