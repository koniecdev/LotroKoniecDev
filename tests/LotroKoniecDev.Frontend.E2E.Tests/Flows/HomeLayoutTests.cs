using LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;
using Microsoft.Playwright;
using Shouldly;

namespace LotroKoniecDev.Frontend.E2E.Tests.Flows;

/// <summary>
/// Side by side, the player and translator boxes have the same height, and the big percentage is centred
/// against its text (#1457). Their texts wrap differently per browser and font, so only a browser shows it.
/// The gap between the boxes and between the sections is never wider than the page's side padding (#1572).
/// A step is as tall as its number badge, and a visitor's top bar fits a phone (#1575). The hero jump lands
/// below the top bar, also where the Discord pill or the signed-in links take a row of their own (#1590).
/// A button that does not fit its row goes under the first one, and no label breaks inside its button (#1582).
/// </summary>
public sealed class HomeLayoutTests : E2ETestBase
{
    private const int StepBadgeSize = 28;

    /// <summary>A visitor's links fit in one row here, and take two with the larger text.</summary>
    private const int NarrowPhoneWidth = 300;

    [Theory]
    [InlineData(1920)]
    // At 960 px the boxes are narrow, so their texts wrap to different heights.
    [InlineData(960)]
    public async Task Player_and_translator_boxes_side_by_side_have_the_same_height(int width)
    {
        // Arrange
        await OpenHomeAsync(width, 1080);

        // Act
        LocatorBoundingBoxResult players = await Page.Locator("#dla-graczy").RequireBoundingBoxAsync();
        LocatorBoundingBoxResult translators = await Page.Locator("#dla-tlumaczy").RequireBoundingBoxAsync();

        // Assert
        players.Y.ShouldBe(translators.Y, 1d);
        players.Height.ShouldBe(translators.Height, 1d);
    }

    [Fact]
    public async Task Progress_percentage_is_centred_vertically_against_its_text()
    {
        // Arrange
        await OpenHomeAsync(1920, 1080);

        // Act
        LocatorBoundingBoxResult number = await Page.Locator(".progress-hero-num").RequireBoundingBoxAsync();
        LocatorBoundingBoxResult text = await Page.Locator(".progress-hero-lbl").RequireBoundingBoxAsync();

        // Assert
        (number.Y + number.Height / 2).ShouldBe(text.Y + text.Height / 2, 1d);
    }

    [Fact]
    public async Task Player_and_translator_boxes_side_by_side_are_24_px_apart()
    {
        // Arrange
        await OpenHomeAsync(1920, 1080);

        // Act
        LocatorBoundingBoxResult players = await Page.Locator("#dla-graczy").RequireBoundingBoxAsync();
        LocatorBoundingBoxResult translators = await Page.Locator("#dla-tlumaczy").RequireBoundingBoxAsync();

        // Assert
        (translators.X - (players.X + players.Width)).ShouldBe(24, 1d);
    }

    [Fact]
    public async Task Player_and_translator_boxes_stacked_on_a_phone_are_20_px_apart()
    {
        // Arrange
        await OpenHomeAsync(390, 844);

        // Act
        LocatorBoundingBoxResult players = await Page.Locator("#dla-graczy").RequireBoundingBoxAsync();
        LocatorBoundingBoxResult translators = await Page.Locator("#dla-tlumaczy").RequireBoundingBoxAsync();

        // Assert
        (translators.Y - (players.Y + players.Height)).ShouldBe(20, 1d);
    }

    [Theory]
    [InlineData(1920, 24)]
    [InlineData(390, 20)]
    public async Task Sections_are_as_far_apart_as_the_box_gap(int width, int expectedGap)
    {
        // Arrange
        await OpenHomeAsync(width, 1080);

        // Act
        LocatorBoundingBoxResult progress = await Page.Locator("#postep").RequireBoundingBoxAsync();
        LocatorBoundingBoxResult players = await Page.Locator("#dla-graczy").RequireBoundingBoxAsync();

        // Assert
        (players.Y - (progress.Y + progress.Height)).ShouldBe(expectedGap, 1d);
    }

    [Theory]
    // The widths where two and three tiles in a row are at their narrowest.
    [InlineData(430)]
    [InlineData(600)]
    public async Task Rounded_number_of_the_size_production_has_fits_its_tile(int width)
    {
        // Arrange: this stack's own catalog is too small for a number that long
        await OpenHomeAsync(width, 900);
        ILocator number = Page.Locator(".home-stats .num").First;
        await number.EvaluateAsync("number => number.textContent = '843\u00A0500+'");

        // Act
        bool spillsOver = await number.EvaluateAsync<bool>("number => number.scrollWidth > number.clientWidth");

        // Assert
        spillsOver.ShouldBeFalse();
    }

    [Fact]
    public async Task One_line_step_is_as_tall_as_its_badge_with_its_text_centred_on_it()
    {
        // Arrange: the third player step fits on one line on a wide screen
        await OpenHomeAsync(1920, 1080);
        ILocator step = Page.Locator("#dla-graczy .steps li").Nth(2);

        // Act
        LocatorBoundingBoxResult stepBox = await step.RequireBoundingBoxAsync();
        LocatorBoundingBoxResult firstWords = await step.Locator("strong").RequireBoundingBoxAsync();

        // Assert: the badge is pinned to the top of the step, 28 px tall
        stepBox.Height.ShouldBe(StepBadgeSize, 0.5d);
        (firstWords.Y + firstWords.Height / 2).ShouldBe(stepBox.Y + StepBadgeSize / 2f, 1d);
    }

    [Fact]
    public async Task Wrapped_step_keeps_its_first_line_centred_on_the_badge()
    {
        // Arrange
        await OpenHomeAsync(390, 844);
        ILocator step = Page.Locator("#dla-graczy .steps li").Nth(1);

        // Act
        LocatorBoundingBoxResult stepBox = await step.RequireBoundingBoxAsync();
        LocatorBoundingBoxResult firstWords = await step.Locator("strong").RequireBoundingBoxAsync();

        // Assert
        stepBox.Height.ShouldBeGreaterThan(StepBadgeSize);
        (firstWords.Y + firstWords.Height / 2).ShouldBe(stepBox.Y + StepBadgeSize / 2f, 1d);
    }

    [Fact]
    public async Task Visitors_links_that_do_not_fit_a_narrow_phone_wrap_instead_of_scrolling_sideways()
    {
        // Arrange
        await OpenHomeAsync(NarrowPhoneWidth, 800);
        await EnlargeTheTopBarTextAsync();

        // Act
        bool scrollsSideways = await Page.Locator(".nav-links")
            .EvaluateAsync<bool>("links => links.scrollWidth > links.clientWidth");
        LocatorBoundingBoxResult login = await TopBarLink(Links.Login).RequireBoundingBoxAsync();
        LocatorBoundingBoxResult signUp = await TopBarLink(Links.SignUp).RequireBoundingBoxAsync();

        // Assert
        signUp.Y.ShouldBeGreaterThanOrEqualTo(login.Y + login.Height, "the links must take two rows here");
        scrollsSideways.ShouldBeFalse();
        (login.X + login.Width).ShouldBeLessThanOrEqualTo(NarrowPhoneWidth);
        (signUp.X + signUp.Width).ShouldBeLessThanOrEqualTo(NarrowPhoneWidth);
    }

    [Theory]
    [InlineData(360, false)]
    // Below about 340 px the Discord pill takes a row of its own, so the top bar is taller still (#1590).
    [InlineData(320, false)]
    [InlineData(320, true)]
    // The signed-in links do not fit next to the logo and the pill, so they take a second row and the bar is
    // about 113 px (#1590).
    [InlineData(1024, true)]
    public async Task Hero_jump_lands_the_players_box_below_the_top_bar(int width, bool signedIn)
    {
        // Arrange
        if (signedIn)
        {
            await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        }

        await OpenHomeAsync(width, 800);

        // Act
        await Page.GetByRole(AriaRole.Link, new() { Name = "Pobierz spolszczenie", Exact = true }).ClickAsync();
        await Page.WaitForFunctionAsync("() => window.scrollY > 0");
        // The box itself, not its heading: the box's top padding would hide a bar up to about 28 px too tall.
        LocatorBoundingBoxResult players = await Page.Locator("#dla-graczy").RequireBoundingBoxAsync();
        LocatorBoundingBoxResult navbar = await Page.Locator("header.nav").RequireBoundingBoxAsync();

        // Assert
        players.Y.ShouldBeGreaterThanOrEqualTo(navbar.Y + navbar.Height - 1);
    }

    [Theory]
    [InlineData(360, false)]
    [InlineData(360, true)]
    // A visitor's links take two rows here, so the bar is at its tallest (#1955).
    [InlineData(NarrowPhoneWidth, false)]
    public async Task Hero_jump_on_a_phone_with_larger_text_lands_the_players_box_below_the_top_bar(int width, bool signedIn)
    {
        // Arrange: the pill wraps by its text on a 360 px phone, where the window width alone would keep it in the
        // logo's row (#1590).
        if (signedIn)
        {
            await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        }

        await OpenHomeAsync(width, 800);
        await EnlargeTheTopBarTextAsync();
        LocatorBoundingBoxResult brand = await Page.Locator("header.nav a.brand").RequireBoundingBoxAsync();
        LocatorBoundingBoxResult pill = await Page.Locator("header.nav a.nav-discord").RequireBoundingBoxAsync();
        pill.Y.ShouldBeGreaterThanOrEqualTo(brand.Y + brand.Height, "the larger text must make the pill wrap");

        // Act
        await Page.GetByRole(AriaRole.Link, new() { Name = "Pobierz spolszczenie", Exact = true }).ClickAsync();
        await Page.WaitForFunctionAsync("() => window.scrollY > 0");
        LocatorBoundingBoxResult players = await Page.Locator("#dla-graczy").RequireBoundingBoxAsync();
        LocatorBoundingBoxResult navbar = await Page.Locator("header.nav").RequireBoundingBoxAsync();

        // Assert
        players.Y.ShouldBeGreaterThanOrEqualTo(navbar.Y + navbar.Height - 1);
    }

    [Theory]
    [InlineData(360, false, 4)]
    [InlineData(360, true, 6)]
    // The boxes have just moved side by side here, so each one is almost as narrow as on a phone.
    [InlineData(900, true, 6)]
    public async Task Every_button_of_the_hero_and_the_boxes_keeps_its_label_on_one_line_inside_its_row(
        int width, bool signedIn, int expectedButtons)
    {
        // Arrange
        if (signedIn)
        {
            await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        }

        await OpenHomeAsync(width, 800);

        // Act
        List<(string Label, LocatorBoundingBoxResult Row, LocatorBoundingBoxResult Box, int LabelLines)> buttons = [];
        foreach (ILocator row in await Page.Locator(".hero-actions, .home-duo .editor-actions").AllAsync())
        {
            LocatorBoundingBoxResult rowBox = await row.RequireBoundingBoxAsync();
            foreach (ILocator button in await row.Locator(".btn").AllAsync())
            {
                buttons.Add((
                    await button.InnerTextAsync(), rowBox, await button.RequireBoundingBoxAsync(), await button.CountTextLinesAsync()));
            }
        }

        // Assert
        buttons.Count.ShouldBe(expectedButtons);
        foreach ((string label, LocatorBoundingBoxResult row, LocatorBoundingBoxResult box, int labelLines) in buttons)
        {
            labelLines.ShouldBe(1, label);
            box.X.ShouldBeGreaterThanOrEqualTo(row.X - 0.5f, label);
            (box.X + box.Width).ShouldBeLessThanOrEqualTo(row.X + row.Width + 0.5f, label);
        }
    }

    [Fact]
    public async Task Signed_in_translators_two_buttons_share_one_row_on_a_wide_screen()
    {
        // Arrange
        await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        await OpenHomeAsync(1280, 900);
        ILocator buttons = Page.Locator("#dla-tlumaczy .editor-actions .btn");

        // Act
        LocatorBoundingBoxResult panel = await buttons.First.RequireBoundingBoxAsync();
        LocatorBoundingBoxResult list = await buttons.Last.RequireBoundingBoxAsync();

        // Assert
        list.Y.ShouldBe(panel.Y, 1d);
        list.X.ShouldBe(panel.X + panel.Width + 10, 1d);
    }

    public HomeLayoutTests(PlaywrightStackFixture fixture) : base(fixture)
    {
    }

    private ILocator TopBarLink(string name) =>
        Page.Locator("header.nav").GetByRole(AriaRole.Link, new() { Name = name, Exact = true });

    /// <summary>To about 130%, as a browser's text size setting makes it.</summary>
    private Task EnlargeTheTopBarTextAsync() =>
        Page.AddStyleTagAsync(new()
        {
            Content = ".brand { font-size: 22px } .nav-discord, .nav-link { font-size: 18px } .nav-user { font-size: 14px }"
        });

    private async Task OpenHomeAsync(int width, int height)
    {
        await Page.SetViewportSizeAsync(width, height);
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}/");
        await Page.WaitForFontsAsync();
    }
}
