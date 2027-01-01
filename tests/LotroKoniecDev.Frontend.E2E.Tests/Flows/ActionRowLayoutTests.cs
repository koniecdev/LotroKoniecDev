using LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;
using Microsoft.Playwright;
using Shouldly;

namespace LotroKoniecDev.Frontend.E2E.Tests.Flows;

/// <summary>
/// On a phone, a button that does not fit its row goes under the first one, and no label breaks inside its button.
/// On a wide screen the same buttons share one row (#1582). <see cref="HomeLayoutTests"/> and
/// <see cref="EditorLayoutTests"/> check the rows of their own pages.
/// </summary>
public sealed class ActionRowLayoutTests : E2ETestBase
{
    private const int PhoneWidth = 360;
    private const int WideScreenWidth = 1280;

    private static readonly LocatorWaitForOptions LongWait = new() { Timeout = 30_000 };

    [Fact]
    public async Task Change_email_buttons_on_a_phone_keep_their_labels_on_one_line()
    {
        // Arrange
        await OpenAsync("/account/change-email", PhoneWidth);
        await Page.Locator("#new-email").WaitForAsync(LongWait);

        // Act
        (LocatorBoundingBoxResult row, List<(LocatorBoundingBoxResult Box, int LabelLines)> buttons) =
            await MeasureTheRowAsync(Page.Locator(".form-actions"));

        // Assert
        buttons.Count.ShouldBe(2);
        foreach ((LocatorBoundingBoxResult box, int labelLines) in buttons)
        {
            labelLines.ShouldBe(1);
            box.X.ShouldBeGreaterThanOrEqualTo(row.X - 0.5f);
            (box.X + box.Width).ShouldBeLessThanOrEqualTo(row.X + row.Width + 0.5f);
        }
    }

    [Fact]
    public async Task Buttons_above_the_history_of_one_term_stay_on_a_phone_screen_with_their_labels_on_one_line()
    {
        // Arrange: the page shows both buttons for any id, so no term has to exist.
        await OpenAsync($"/glossary/history?entry={Guid.NewGuid()}", PhoneWidth);

        // Act
        (_, List<(LocatorBoundingBoxResult Box, int LabelLines)> buttons) =
            await MeasureTheRowAsync(Page.Locator(".head-actions"));

        // Assert: this row can grow with its buttons, so only the screen shows that one left it.
        buttons.Count.ShouldBe(2);
        foreach ((LocatorBoundingBoxResult box, int labelLines) in buttons)
        {
            labelLines.ShouldBe(1);
            box.X.ShouldBeGreaterThanOrEqualTo(0);
            (box.X + box.Width).ShouldBeLessThanOrEqualTo(PhoneWidth);
        }
    }

    [Theory]
    [InlineData("/account/change-email", ".form-actions")]
    [InlineData("/glossary/history?entry=0197a5c0-0000-7000-8000-000000001582", ".head-actions")]
    public async Task Two_buttons_that_fit_a_wide_screen_share_one_row(string path, string rowSelector)
    {
        // Arrange
        await OpenAsync(path, WideScreenWidth);
        await Page.Locator(rowSelector).WaitForAsync(LongWait);

        // Act
        (_, List<(LocatorBoundingBoxResult Box, int LabelLines)> buttons) =
            await MeasureTheRowAsync(Page.Locator(rowSelector));

        // Assert: the row centres a link and a button of different heights, so the middles are level, not the tops.
        buttons.Count.ShouldBe(2);
        LocatorBoundingBoxResult first = buttons[0].Box;
        LocatorBoundingBoxResult second = buttons[1].Box;
        (second.Y + second.Height / 2).ShouldBe(first.Y + first.Height / 2, 1d);
        second.X.ShouldBe(first.X + first.Width + 10, 1d);
    }

    public ActionRowLayoutTests(PlaywrightStackFixture fixture) : base(fixture)
    {
    }

    private async Task OpenAsync(string path, int width)
    {
        await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        await Page.SetViewportSizeAsync(width, 800);
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}{path}");
        await Page.WaitForFontsAsync();
    }

    private static async Task<(LocatorBoundingBoxResult Row, List<(LocatorBoundingBoxResult Box, int LabelLines)> Buttons)>
        MeasureTheRowAsync(ILocator row)
    {
        LocatorBoundingBoxResult rowBox = await row.RequireBoundingBoxAsync();
        List<(LocatorBoundingBoxResult Box, int LabelLines)> buttons = [];
        foreach (ILocator button in await row.Locator(".btn").AllAsync())
        {
            buttons.Add((await button.RequireBoundingBoxAsync(), await button.CountTextLinesAsync()));
        }

        return (rowBox, buttons);
    }
}
