using Microsoft.Playwright;

namespace LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;

internal static class PersonDoubleClick
{
    /// <summary>Operating systems accept up to about 500 ms between the two clicks.</summary>
    private const int SecondClickDelayMs = 200;

    /// <summary>
    /// Not DblClickAsync: the browser folds its two clicks into one request, so a test would pass without the script
    /// that stops the second one.
    /// </summary>
    public static async Task ClickTwiceLikeAPersonAsync(this ILocator button)
    {
        await button.ScrollIntoViewIfNeededAsync();
        LocatorBoundingBoxResult box = await button.BoundingBoxAsync()
            ?? throw new InvalidOperationException("The button to double-click is not visible.");
        float x = box.X + box.Width / 2;
        float y = box.Y + box.Height / 2;

        await button.Page.Mouse.ClickAsync(x, y);
        await button.Page.WaitForTimeoutAsync(SecondClickDelayMs);
        await button.Page.Mouse.ClickAsync(x, y);
    }
}
