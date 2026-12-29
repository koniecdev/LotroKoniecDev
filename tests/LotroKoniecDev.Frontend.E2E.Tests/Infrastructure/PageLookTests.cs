using System.Buffers.Binary;
using Microsoft.Playwright;
using Shouldly;

namespace LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;

/// <summary>
/// The pictures of a look must be true (#1934): a session changes a page because of what they show. The tests
/// use small pages of their own, so a change of the website never breaks them.
/// </summary>
public sealed class PageLookTests : E2ETestBase, IDisposable
{
    private const string FolderVariable = "LOOK_DIR";
    private const string ImageHost = "https://images.test";

    /// <summary>1000 px of page above an image that is another file on a screen of 1900 px or more.</summary>
    private const string PageWithAnImagePerWidth =
        $"""
        <body style="margin:0">
        <div style="height:1000px"></div>
        <picture>
            <source media="(min-width: 1900px)" srcset="{ImageHost}/wide.svg">
            <img src="{ImageHost}/narrow.svg" loading="lazy" alt="" style="display:block">
        </picture>
        </body>
        """;

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("page-look-");

    [Theory]
    [InlineData(390, new[] { 2400, 720 })]
    [InlineData(1280, new[] { 1620, 1500 })]
    [InlineData(1920, new[] { 1080, 1080, 1080 })]
    public async Task SaveLookAsync_PageTallerThanOnePicture_SavesAllOfItWithAnOverlapOf120Px(int width, int[] expectedHeights)
    {
        // Arrange
        await Page.SetContentAsync("""<body style="margin:0"><div style="height:3000px"></div></body>""");

        // Act
        await Page.SaveLookAsync("tall", folder: _folder.FullName);

        // Assert
        PictureHeights("tall", width).ShouldBe(expectedHeights);
    }

    [Fact]
    public async Task SaveLookAsync_NewWidthPicksAnImageThatComesLate_SavesThePageWithThatImage()
    {
        // Arrange
        await AnswerImagesAsync(async route =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500));
            await route.FulfillAsync(Svg(height: route.Request.Url.EndsWith("wide.svg", StringComparison.Ordinal) ? 900 : 100));
        });
        await Page.SetContentAsync(PageWithAnImagePerWidth);

        // Act
        await Page.SaveLookAsync("late", folder: _folder.FullName);

        // Assert: 1000 px and the 900 px of the wide image, in two pictures.
        PictureHeights("late", 1920).ShouldBe([1080, 940]);
    }

    [Fact]
    public async Task SaveLookAsync_ImageThatFailsToLoad_StillSavesThePage()
    {
        // Arrange
        await AnswerImagesAsync(route => route.AbortAsync());
        await Page.SetContentAsync(PageWithAnImagePerWidth);

        // Act
        await Page.SaveLookAsync("broken", folder: _folder.FullName);

        // Assert
        PictureHeights("broken", 1920).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task SaveLookAsync_ImageThatNeverComes_FailsAndSavesNoPicture()
    {
        // Arrange
        await AnswerImagesAsync(_ => Task.CompletedTask);
        await Page.SetContentAsync(PageWithAnImagePerWidth);

        // Act
        PlaywrightException error = await Should.ThrowAsync<PlaywrightException>(
            () => Page.SaveLookAsync("never", folder: _folder.FullName));

        // Assert
        error.Message.ShouldContain("An image of the page did not load in 10 seconds.");
        _folder.GetFiles().ShouldBeEmpty();
    }

    [Fact]
    public async Task SaveLookAsync_ControlsOfOneRow_ListsTheEdgesOfTheVisibleOnes()
    {
        // Arrange
        await Page.SetContentAsync(
            """
            <style>body > * { position: absolute; box-sizing: border-box; margin: 0 }</style>
            <input id="search" style="top:40px; left:20px; height:49px">
            <button style="top:44px; left:250px; height:45px">
                Szukaj
                teraz
            </button>
            <button aria-label="Kopiuj" style="top:44px; left:340px; height:45px"></button>
            <input name="Note" style="top:100px; left:20px; height:49px">
            <input id="warn" type="checkbox" style="top:160px; left:20px">
            <button hidden>Ukryty</button>
            """);

        // Act
        await Page.SaveLookAsync("row", folder: _folder.FullName);

        // Assert
        (await EdgesAsync("row", 1280)).ShouldBe(
        [
            "no sideways scroll",
            "top 40 bottom 89 left 20 search",
            "top 44 bottom 89 left 250 Szukaj teraz",
            "top 44 bottom 89 left 340 Kopiuj",
            "top 100 bottom 149 left 20 Note"
        ]);
    }

    [Theory]
    [InlineData(390, "the page scrolls sideways")]
    [InlineData(1280, "no sideways scroll")]
    public async Task SaveLookAsync_PageWiderThanAPhone_SaysAtWhichWidthItScrollsSideways(int width, string expectedLine)
    {
        // Arrange
        await Page.SetContentAsync("""<div style="width:700px; height:20px"></div>""");

        // Act
        await Page.SaveLookAsync("wide", folder: _folder.FullName);

        // Assert
        (await EdgesAsync("wide", width))[0].ShouldBe(expectedLine);
    }

    [Fact]
    public async Task SaveLookAsync_PartOfThePage_SavesOnlyThatPart()
    {
        // Arrange
        await Page.SetContentAsync(
            """
            <button>Poza częścią</button>
            <section style="height:300px"></section>
            """);

        // Act
        await Page.SaveLookAsync("part", Page.Locator("section"), _folder.FullName);

        // Assert
        PictureHeights("part", 1280).ShouldBe([300]);
        (await EdgesAsync("part", 1280)).ShouldBe(["no sideways scroll"]);
    }

    [Fact]
    public async Task SaveLookAsync_NoFolderAndNoVariable_SaysWhichVariableToSet()
    {
        // Arrange: a session that runs a look has the variable set.
        string? before = Environment.GetEnvironmentVariable(FolderVariable);
        Environment.SetEnvironmentVariable(FolderVariable, null);

        try
        {
            // Act
            InvalidOperationException error = await Should.ThrowAsync<InvalidOperationException>(() => Page.SaveLookAsync("none"));

            // Assert
            error.Message.ShouldContain(FolderVariable);
        }
        finally
        {
            Environment.SetEnvironmentVariable(FolderVariable, before);
        }
    }

    public void Dispose()
    {
        _folder.Delete(recursive: true);
    }

    public PageLookTests(PlaywrightStackFixture fixture) : base(fixture)
    {
    }

    private static RouteFulfillOptions Svg(int height) => new()
    {
        ContentType = "image/svg+xml",
        Body = $"""<svg xmlns="http://www.w3.org/2000/svg" width="300" height="{height}"/>"""
    };

    private async Task AnswerImagesAsync(Func<IRoute, Task> answer) => await Page.RouteAsync($"{ImageHost}/**", answer);

    private async Task<string[]> EdgesAsync(string name, int width) =>
        await File.ReadAllLinesAsync(Path.Combine(_folder.FullName, $"{name}-{width}.txt"));

    /// <summary>The height stands in bytes 20 to 23 of every PNG file.</summary>
    private int[] PictureHeights(string name, int width) =>
        _folder.GetFiles($"{name}-{width}-*.png")
            .OrderBy(file => file.Name, StringComparer.Ordinal)
            .Select(file => BinaryPrimitives.ReadInt32BigEndian(File.ReadAllBytes(file.FullName).AsSpan(20, 4)))
            .ToArray();
}
