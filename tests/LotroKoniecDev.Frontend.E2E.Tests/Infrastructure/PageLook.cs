using Microsoft.Playwright;

namespace LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;

/// <summary>
/// Saves the pictures a session opens after it changed a page (<c>/ticket</c> step 7, #1934). Only an ignored
/// test under <c>Look/</c> calls it. The recipe is in this project's README.
/// </summary>
internal static class PageLook
{
    private const string FolderVariable = "LOOK_DIR";

    // The Read tool shows a picture of this size as it is. It shrinks a much bigger one, and a small
    // defect no longer shows in it.
    private const float MaxPictureHeight = 2400;
    private const float MaxPicturePixels = 1920 * 1080;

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
    /// <c>name-width.txt</c>.
    /// </summary>
    public static async Task SaveLookAsync(this IPage page, string name, ILocator? part = null)
    {
        string folder = Environment.GetEnvironmentVariable(FolderVariable)
            ?? throw new InvalidOperationException($"Set {FolderVariable} to the folder for the pictures.");
        Directory.CreateDirectory(folder);
        ILocator area = part ?? page.Locator("html");

        foreach (ViewportSize window in Windows)
        {
            await page.SetViewportSizeAsync(window.Width, window.Height);
            await page.WaitForFontsAsync();
            await page.EvaluateAsync("() => window.scrollTo({ top: 0, behavior: 'instant' })");

            string file = Path.Combine(folder, $"{name}-{window.Width}");
            await File.WriteAllLinesAsync($"{file}.txt", await area.EvaluateAsync<string[]>(ListControls));

            LocatorBoundingBoxResult box = await area.RequireBoundingBoxAsync();
            float height = Math.Min(MaxPictureHeight, MathF.Floor(MaxPicturePixels / box.Width));
            int pictures = Math.Max(1, (int)MathF.Ceiling((box.Height - 1) / height));

            for (int index = 0; index < pictures; index++)
            {
                float top = index * height;
                await page.ScreenshotAsync(new PageScreenshotOptions
                {
                    Path = $"{file}-{index + 1}.png",
                    FullPage = true,
                    Clip = new Clip
                    {
                        X = box.X,
                        Y = box.Y + top,
                        Width = box.Width,
                        Height = Math.Min(height, box.Height - top)
                    }
                });
            }
        }
    }
}
