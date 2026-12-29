using Microsoft.Playwright;

namespace LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;

/// <summary>
/// Saves the pictures a session opens after it changed a page (<c>/ticket</c> step 7, #1934). An ignored test
/// under <c>Look/</c> calls it. The recipe is in this project's README.
/// </summary>
internal static class PageLook
{
    private const string FolderVariable = "LOOK_DIR";

    // The Read tool shows a picture of this size as it is. It shrinks a much bigger one, and a small
    // defect no longer shows in it.
    private const float MaxPictureHeight = 2400;
    private const float MaxPicturePixels = 1920 * 1080;

    // A row on the cut between two pictures is whole in one of them.
    private const float PictureOverlap = 120;

    // A new width can pick another image, such as the home page's Discord band, and a lazy image loads only
    // near the screen. Without the wait the picture shows a hole. An image that fails to load is no reason to
    // stop, because a visitor sees it broken too.
    private const string WaitForImages =
        """
        async () => {
            await new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done)));
            const loaded = [...document.images].map(image => {
                image.loading = 'eager';
                return image.decode().catch(() => {});
            });
            const limit = new Promise((_, fail) =>
                setTimeout(() => fail(new Error('An image of the page did not load in 10 seconds.')), 10_000));
            await Promise.race([Promise.all(loaded), limit]);
        }
        """;

    private const string ListControls =
        """
        area => [
            document.documentElement.scrollWidth > document.documentElement.clientWidth
                ? 'the page scrolls sideways'
                : 'no sideways scroll',
            ...[...area.querySelectorAll('input:not([type=checkbox], [type=radio]), select, textarea, button, summary, .btn')]
                .filter(control => control.checkVisibility())
                .map(control => {
                    const box = control.getBoundingClientRect();
                    const text = control.matches('input, select, textarea') ? control.name : control.textContent;
                    const name = control.id || control.ariaLabel || text.replace(/\s+/g, ' ').trim().slice(0, 40);
                    return `top ${Math.round(box.top)} bottom ${Math.round(box.bottom)} left ${Math.round(box.left)} ${name}`;
                })
        ]
        """;

    private static readonly ViewportSize[] Windows =
    [
        new() { Width = 390, Height = 844 },
        new() { Width = 1280, Height = 800 },
        new() { Width = 1920, Height = 1080 }
    ];

    /// <summary>
    /// At each window size, saves the whole page, or only <paramref name="part"/>, from top to bottom as
    /// <c>name-width-1.png</c>, <c>name-width-2.png</c> and so on, and the edges of its controls as
    /// <c>name-width.txt</c>. With no <paramref name="folder"/> they go to the one <c>LOOK_DIR</c> names.
    /// </summary>
    public static async Task SaveLookAsync(this IPage page, string name, ILocator? part = null, string? folder = null)
    {
        folder ??= Environment.GetEnvironmentVariable(FolderVariable)
            ?? throw new InvalidOperationException($"Set {FolderVariable} to the folder for the pictures.");
        Directory.CreateDirectory(folder);
        ILocator area = part ?? page.Locator("html");

        foreach (ViewportSize window in Windows)
        {
            await page.SetViewportSizeAsync(window.Width, window.Height);
            await page.WaitForFontsAsync();
            await page.EvaluateAsync(WaitForImages);
            await page.EvaluateAsync("() => window.scrollTo({ top: 0, behavior: 'instant' })");

            string file = Path.Combine(folder, $"{name}-{window.Width}");
            await File.WriteAllLinesAsync($"{file}.txt", await area.EvaluateAsync<string[]>(ListControls));
            await SavePicturesAsync(page, await area.RequireBoundingBoxAsync(), file);
        }
    }

    private static async Task SavePicturesAsync(IPage page, LocatorBoundingBoxResult area, string file)
    {
        float height = Math.Min(MaxPictureHeight, MathF.Floor(MaxPicturePixels / area.Width));
        float top = 0;
        int number = 1;
        bool more = true;

        while (more)
        {
            await page.ScreenshotAsync(new PageScreenshotOptions
            {
                Path = $"{file}-{number}.png",
                FullPage = true,
                Clip = new Clip
                {
                    X = area.X,
                    Y = area.Y + top,
                    Width = area.Width,
                    Height = Math.Min(height, area.Height - top)
                }
            });

            more = top + height < area.Height;
            top += height - PictureOverlap;
            number++;
        }
    }
}
