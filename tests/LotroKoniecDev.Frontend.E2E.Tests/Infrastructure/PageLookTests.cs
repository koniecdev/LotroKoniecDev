using System.Buffers.Binary;
using System.Globalization;
using Microsoft.Playwright;
using Shouldly;

namespace LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;

/// <summary>
/// The pictures of a look must be true (#1934): a session changes a page because of what they show. The tests
/// use small pages of their own. Only the test of a late font takes a file of the website.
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

    private const string Red = "255,0,0";
    private const string Green = "0,128,0";
    private const string Blue = "0,0,255";

    /// <summary>The colour of the first and the last pixel of a PNG file, given as base64.</summary>
    private const string ReadCorners =
        """
        async picture => {
            const image = new Image();
            image.src = `data:image/png;base64,${picture}`;
            await image.decode();
            const canvas = document.createElement('canvas');
            canvas.width = image.width;
            canvas.height = image.height;
            const context = canvas.getContext('2d');
            context.drawImage(image, 0, 0);
            const colour = (x, y) => [...context.getImageData(x, y, 1, 1).data.slice(0, 3)].join(',');
            return [colour(0, 0), colour(image.width - 1, image.height - 1)];
        }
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
            <button style="visibility:hidden">Niewidoczny</button>
            <button style="opacity:0">Przezroczysty</button>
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

    [Fact]
    public async Task SaveLookAsync_PageScrolledDown_ListsTheEdgesFromTheTopOfThePage()
    {
        // Arrange
        await Page.SetContentAsync(
            """
            <body style="margin:0">
            <div style="height:3000px"></div>
            <button id="save" style="position:absolute; box-sizing:border-box; top:40px; left:20px; height:45px">Zapisz</button>
            </body>
            """);
        await Page.EvaluateAsync("() => window.scrollTo(0, 1500)");

        // Act
        await Page.SaveLookAsync("scrolled", folder: _folder.FullName);

        // Assert
        (await EdgesAsync("scrolled", 390)).ShouldBe(["no sideways scroll", "top 40 bottom 85 left 20 save"]);
    }

    [Fact]
    public async Task SaveLookAsync_FolderThatDoesNotExist_MakesIt()
    {
        // Arrange
        await Page.SetContentAsync("<button>Zapisz</button>");
        string folder = Path.Combine(_folder.FullName, "new", "look");

        // Act
        await Page.SaveLookAsync("made", folder: folder);

        // Assert
        File.Exists(Path.Combine(folder, "made-390-1.png")).ShouldBeTrue();
    }

    [Fact]
    public async Task SaveLookAsync_ControlsThatAreNoInputOrButton_ListsThemToo()
    {
        // Arrange
        await Page.SetContentAsync(
            """
            <a class="btn" id="link" href="#">Zobacz</a>
            <details><summary id="more">Dodaj termin</summary></details>
            <select id="status"><option>Zatwierdzone</option></select>
            <textarea id="forms"></textarea>
            """);

        // Act
        await Page.SaveLookAsync("kinds", folder: _folder.FullName);

        // Assert
        (await EdgesAsync("kinds", 390)).Skip(1).Select(line => line.Split(' ')[^1])
            .ShouldBe(["link", "more", "status", "forms"]);
    }

    [Fact]
    public async Task SaveLookAsync_RadioButton_IsNotListed()
    {
        // Arrange
        await Page.SetContentAsync(
            """
            <input type="radio" name="kind">
            <button>Dalej</button>
            """);

        // Act
        await Page.SaveLookAsync("radio", folder: _folder.FullName);

        // Assert
        string[] lines = await EdgesAsync("radio", 1280);
        lines.Length.ShouldBe(2);
        lines[1].ShouldEndWith(" Dalej");
    }

    [Fact]
    public async Task SaveLookAsync_LabelLongerThan40Characters_ListsItsFirst40()
    {
        // Arrange
        string first40 = new string('a', 39) + "b";
        await Page.SetContentAsync($"<button>{first40}cd</button>");

        // Act
        await Page.SaveLookAsync("long", folder: _folder.FullName);

        // Assert
        (await EdgesAsync("long", 1280))[1].ShouldEndWith($" {first40}");
    }

    [Fact]
    public async Task SaveLookAsync_PageTallerThanOnePicture_EachPictureShowsItsOwnSlice()
    {
        // Arrange: three bands of 1000 px.
        await Page.SetContentAsync(
            """
            <body style="margin:0">
            <div style="height:1000px; background:rgb(255,0,0)"></div>
            <div style="height:1000px; background:rgb(0,128,0)"></div>
            <div style="height:1000px; background:rgb(0,0,255)"></div>
            </body>
            """);

        // Act
        await Page.SaveLookAsync("bands", folder: _folder.FullName);

        // Assert: the pictures show 0 to 1080, 960 to 2040 and 1920 to 3000.
        string[] first = await Page.EvaluateAsync<string[]>(
            ReadCorners, Convert.ToBase64String(await File.ReadAllBytesAsync(Path.Combine(_folder.FullName, "bands-1920-1.png"))));
        string[] second = await Page.EvaluateAsync<string[]>(
            ReadCorners, Convert.ToBase64String(await File.ReadAllBytesAsync(Path.Combine(_folder.FullName, "bands-1920-2.png"))));
        string[] third = await Page.EvaluateAsync<string[]>(
            ReadCorners, Convert.ToBase64String(await File.ReadAllBytesAsync(Path.Combine(_folder.FullName, "bands-1920-3.png"))));
        first.ShouldBe([Red, Green]);
        second.ShouldBe([Red, Blue]);
        third.ShouldBe([Green, Blue]);
    }

    [Fact]
    public async Task SaveLookAsync_PartAwayFromThePageCorner_SavesThatPartAndNothingAroundIt()
    {
        // Arrange
        await Page.SetContentAsync(
            """
            <body style="margin:0">
            <div style="height:500px; background:rgb(255,0,0)"></div>
            <section style="margin-left:200px; width:400px; height:300px; background:rgb(0,0,255)"></section>
            </body>
            """);

        // Act
        await Page.SaveLookAsync("corner", Page.Locator("section"), _folder.FullName);

        // Assert
        string[] corners = await Page.EvaluateAsync<string[]>(
            ReadCorners, Convert.ToBase64String(await File.ReadAllBytesAsync(Path.Combine(_folder.FullName, "corner-1280-1.png"))));
        corners.ShouldBe([Blue, Blue]);
    }

    [Fact]
    public async Task SaveLookAsync_FontThatComesLate_MeasuresThePageWithThatFont()
    {
        // Arrange: the website's own font, one second late.
        await Page.RouteAsync("**/fonts/manrope-latin.woff2", async route =>
        {
            IAPIResponse font = await route.FetchAsync();
            byte[] body = await font.BodyAsync();
            await Task.Delay(TimeSpan.FromSeconds(1));
            await route.FulfillAsync(new RouteFulfillOptions
            {
                Status = 200,
                ContentType = "font/woff2",
                BodyBytes = body,
                Headers = new Dictionary<string, string> { ["access-control-allow-origin"] = "*" }
            });
        });
        await Page.SetContentAsync(
            $$"""
            <style>
                @font-face { font-family: Late; src: url("{{Fixture.FrontendBaseUrl}}/fonts/manrope-latin.woff2") format("woff2"); font-display: swap; }
                body { margin: 0; font: 20px monospace }
            </style>
            <span>WWWWWWWW</span><button id="next">Dalej</button>
            """);
        ILocator button = Page.Locator("#next");
        float leftBeforeTheFont = (await button.RequireBoundingBoxAsync()).X;
        await Page.Locator("span").EvaluateAsync("span => { span.style.fontFamily = 'Late, monospace'; }");

        // Act
        await Page.SaveLookAsync("font", folder: _folder.FullName);

        // Assert
        await Page.WaitForFontsAsync();
        float left = (await button.RequireBoundingBoxAsync()).X;
        left.ShouldNotBe(leftBeforeTheFont);
        string expected = Math.Round(left, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture);
        (await EdgesAsync("font", 390))[1].ShouldContain($" left {expected} ");
    }

    [Fact]
    public async Task SaveLookAsync_LazyImageFarBelowTheScreen_SavesThePageWithThatImage()
    {
        // Arrange
        await Page.RouteAsync("https://images.test/**", route => route.FulfillAsync(new RouteFulfillOptions
        {
            ContentType = "image/svg+xml",
            Body = """<svg xmlns="http://www.w3.org/2000/svg" width="300" height="100"/>"""
        }));
        await Page.SetContentAsync(
            """
            <body style="margin:0">
            <div style="height:6000px"></div>
            <img src="https://images.test/far.svg" loading="lazy" alt="" style="display:block">
            </body>
            """);

        // Act
        await Page.SaveLookAsync("far", folder: _folder.FullName);

        // Assert
        PictureHeights("far", 390).ShouldBe([2400, 2400, 1540]);
    }

    [Fact]
    public async Task SaveLookAsync_ContentThatSpillsOutOfThePage_IsInThePicture()
    {
        // Arrange
        await Page.SetContentAsync(
            """
            <!DOCTYPE html>
            <body style="margin:0"><footer style="height:1200px"><div style="height:1400px"></div></footer></body>
            """);

        // Act
        await Page.SaveLookAsync("spill", folder: _folder.FullName);

        // Assert
        PictureHeights("spill", 1280).ShouldBe([1400]);
    }

    [Fact]
    public async Task SaveLookAsync_SecondLookAtAShorterPage_LeavesNoPictureOfTheFirst()
    {
        // Arrange
        await Page.SetContentAsync("""<body style="margin:0"><div style="height:3000px"></div></body>""");
        await Page.SaveLookAsync("again", folder: _folder.FullName);
        await Page.SetContentAsync("""<body style="margin:0"><div style="height:1200px"></div></body>""");

        // Act
        await Page.SaveLookAsync("again", folder: _folder.FullName);

        // Assert
        PictureHeights("again", 390).ShouldBe([1200]);
    }

    [Fact]
    public async Task SaveLookAsync_PartHiddenOnAPhone_SaysSoAndSavesTheOtherWidths()
    {
        // Arrange
        await Page.SetContentAsync(
            """
            <style>@media (max-width: 600px) { section { display: none } }</style>
            <section style="height:300px"></section>
            """);

        // Act
        await Page.SaveLookAsync("hidden", Page.Locator("section"), _folder.FullName);

        // Assert
        (await EdgesAsync("hidden", 390)).ShouldBe(["not shown at this width"]);
        PictureHeights("hidden", 390).ShouldBeEmpty();
        PictureHeights("hidden", 1280).ShouldBe([300]);
    }

    [Fact]
    public async Task SaveLookAsync_PartThatIsAButton_ListsThatButton()
    {
        // Arrange
        await Page.SetContentAsync("""<button style="position:absolute; box-sizing:border-box; top:40px; left:20px; height:45px">Zapisz</button>""");

        // Act
        await Page.SaveLookAsync("button", Page.Locator("button"), _folder.FullName);

        // Assert
        (await EdgesAsync("button", 1280)).ShouldBe(["no sideways scroll", "top 40 bottom 85 left 20 Zapisz"]);
    }

    [Fact]
    public async Task SaveLookAsync_AfterTheLook_ThePageHasItsWindowSizeBack()
    {
        // Arrange
        await Page.SetViewportSizeAsync(700, 500);

        // Act
        await Page.SaveLookAsync("size", folder: _folder.FullName);

        // Assert
        (Page.ViewportSize!.Width, Page.ViewportSize.Height).ShouldBe((700, 500));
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
