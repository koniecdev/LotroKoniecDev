using LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;
using Microsoft.Playwright;
using Shouldly;

namespace LotroKoniecDev.Frontend.E2E.Tests.Flows;

/// <summary>
/// On a phone, a button that does not fit its row goes under the first one, and no label breaks inside its button
/// (#1582). <see cref="HomeLayoutTests"/> and <see cref="EditorLayoutTests"/> check the rows of their own pages.
/// </summary>
public sealed class ActionRowLayoutTests : E2ETestBase
{
    private const int PhoneWidth = 360;

    private static readonly LocatorWaitForOptions LongWait = new() { Timeout = 30_000 };

    [Fact]
    public async Task Change_email_buttons_on_a_phone_keep_their_labels_on_one_line()
    {
        // Arrange
        await OpenOnAPhoneAsync("/account/change-email");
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
    public async Task Buttons_above_the_history_of_one_term_keep_their_labels_on_one_line_on_a_phone()
    {
        // Arrange: the page shows both buttons for any id, so no term has to exist.
        await OpenOnAPhoneAsync($"/glossary/history?entry={Guid.NewGuid()}");

        // Act
        (LocatorBoundingBoxResult row, List<(LocatorBoundingBoxResult Box, int LabelLines)> buttons) =
            await MeasureTheRowAsync(Page.Locator(".head-actions"));

        // Assert
        buttons.Count.ShouldBe(2);
        foreach ((LocatorBoundingBoxResult box, int labelLines) in buttons)
        {
            labelLines.ShouldBe(1);
            box.X.ShouldBeGreaterThanOrEqualTo(row.X - 0.5f);
            (box.X + box.Width).ShouldBeLessThanOrEqualTo(row.X + row.Width + 0.5f);
        }
    }

    public ActionRowLayoutTests(PlaywrightStackFixture fixture) : base(fixture)
    {
    }

    private async Task OpenOnAPhoneAsync(string path)
    {
        await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        await Page.SetViewportSizeAsync(PhoneWidth, 800);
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
