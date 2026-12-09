using LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;
using Microsoft.Playwright;
using Shouldly;

namespace LotroKoniecDev.Frontend.E2E.Tests.Flows;

/// <summary>
/// The footer on every page: left-aligned columns that stack on a phone, the risk note at the left edge with
/// a readable line length, and the bottom row split to both sides (#1575). The partner logo keeps its size in
/// its column, with a link as big as the image (#1681).
/// </summary>
public sealed class FooterLayoutTests : E2ETestBase
{
    /// <summary>
    /// The paragraphs' 70ch limit: 70 times the width of a "0" of the footer's 11 px monospace font, 7 px each.
    /// The letter spacing is extra, so a line holds about 62 characters.
    /// </summary>
    private const int ReadableLineWidth = 490;

    private const string PartnerName = "Śródziemie Wiki";

    /// <summary>The logo's file is 250 × 65; the footer shows it at half that size.</summary>
    private const float PartnerLogoWidth = 125;

    private const float PartnerLogoHeight = 32.5f;

    [Theory]
    [InlineData("/", 1920)]
    [InlineData("/translations", 1366)]
    [InlineData("/regulamin", 1920)]
    [InlineData("/", 390)]
    public async Task Risk_note_starts_at_the_left_edge_and_keeps_a_readable_line(string path, int width)
    {
        // Arrange
        await OpenAsync(path, width, 1080);
        LocatorBoundingBoxResult columns = await Page.Locator("footer .foot-grid").RequireBoundingBoxAsync();

        // Act
        LocatorBoundingBoxResult note = await Page.Locator("footer .risk-note").RequireBoundingBoxAsync();

        // Assert
        note.X.ShouldBe(columns.X, 1d);
        note.Width.ShouldBeLessThanOrEqualTo(Math.Min(ReadableLineWidth + 1, columns.Width));
    }

    [Fact]
    public async Task Columns_sit_side_by_side_on_a_wide_screen()
    {
        // Arrange
        await OpenAsync("/", 1366, 1080);

        // Act
        IReadOnlyList<LocatorBoundingBoxResult> columns = await ColumnBoxesAsync();

        // Assert
        columns.Count.ShouldBe(4);
        columns[1].Y.ShouldBe(columns[0].Y, 1d);
        columns[2].Y.ShouldBe(columns[0].Y, 1d);
        columns[3].Y.ShouldBe(columns[0].Y, 1d);
        columns[1].X.ShouldBeGreaterThan(columns[0].X + columns[0].Width);
        columns[2].X.ShouldBeGreaterThan(columns[1].X + columns[1].Width);
        columns[3].X.ShouldBeGreaterThan(columns[2].X + columns[2].Width);
    }

    [Fact]
    public async Task Columns_stack_at_the_left_edge_on_a_phone()
    {
        // Arrange
        await OpenAsync("/", 390, 844);

        // Act
        IReadOnlyList<LocatorBoundingBoxResult> columns = await ColumnBoxesAsync();

        // Assert
        columns.Count.ShouldBe(4);
        columns[1].X.ShouldBe(columns[0].X, 1d);
        columns[2].X.ShouldBe(columns[0].X, 1d);
        columns[3].X.ShouldBe(columns[0].X, 1d);
        columns[1].Y.ShouldBeGreaterThanOrEqualTo(columns[0].Y + columns[0].Height);
        columns[2].Y.ShouldBeGreaterThanOrEqualTo(columns[1].Y + columns[1].Height);
        columns[3].Y.ShouldBeGreaterThanOrEqualTo(columns[2].Y + columns[2].Height);
    }

    /// <summary>641 px is the narrowest four-column width, where the partner column leaves the text columns least room.</summary>
    [Fact]
    public async Task Columns_keep_their_words_inside_at_the_narrowest_four_column_width()
    {
        // Arrange
        await OpenAsync("/", 641, 1080);

        // Act
        int[] overflows = await Page.Locator("footer .foot-grid > *")
            .EvaluateAllAsync<int[]>("columns => columns.map(column => column.scrollWidth - column.clientWidth)");

        // Assert
        overflows.Length.ShouldBe(4);
        overflows.ShouldAllBe(overflow => overflow <= 0);
    }

    [Fact]
    public async Task Bottom_row_puts_the_copyright_left_and_the_artist_right()
    {
        // Arrange
        await OpenAsync("/", 1366, 1080);
        LocatorBoundingBoxResult columns = await Page.Locator("footer .foot-grid").RequireBoundingBoxAsync();

        // Act
        LocatorBoundingBoxResult copyright = await Page.Locator("footer .foot-bottom p").First.RequireBoundingBoxAsync();
        LocatorBoundingBoxResult credit = await Page.Locator("footer .foot-credit").RequireBoundingBoxAsync();

        // Assert
        copyright.X.ShouldBe(columns.X, 1d);
        (credit.X + credit.Width).ShouldBe(columns.X + columns.Width, 1d);
        credit.Y.ShouldBe(copyright.Y, 1d);
    }

    [Theory]
    [InlineData(390)]
    [InlineData(700)]
    [InlineData(1366)]
    public async Task Partner_logo_keeps_its_size_inside_its_column(int width)
    {
        // Arrange
        await OpenAsync("/", width, 1080);
        LocatorBoundingBoxResult column = await Page.Locator("footer .foot-grid > *").Nth(3).RequireBoundingBoxAsync();

        // Act
        LocatorBoundingBoxResult logo = await PartnerLogo().RequireBoundingBoxAsync();

        // Assert
        logo.Width.ShouldBe(PartnerLogoWidth, 1d);
        logo.Height.ShouldBe(PartnerLogoHeight, 1d);
        logo.X.ShouldBe(column.X, 1d);
        (logo.X + logo.Width).ShouldBeLessThanOrEqualTo(column.X + column.Width + 1);
    }

    [Theory]
    [InlineData(390)]
    [InlineData(1366)]
    public async Task Partner_link_is_as_big_as_its_logo(int width)
    {
        // Arrange
        await OpenAsync("/", width, 1080);
        LocatorBoundingBoxResult logo = await PartnerLogo().RequireBoundingBoxAsync();

        // Act
        LocatorBoundingBoxResult link = await PartnerLink().RequireBoundingBoxAsync();

        // Assert
        link.X.ShouldBe(logo.X, 1d);
        link.Y.ShouldBe(logo.Y, 1d);
        link.Width.ShouldBe(logo.Width, 1d);
        link.Height.ShouldBe(logo.Height, 1d);
    }

    [Fact]
    public async Task Partner_logo_loads_the_whole_file()
    {
        // Arrange
        await OpenAsync("/", 1366, 1080);

        // Act
        int[] size = await PartnerLogo().EvaluateAsync<int[]>("image => [image.naturalWidth, image.naturalHeight]");

        // Assert
        size.ShouldBe([250, 65]);
    }

    public FooterLayoutTests(PlaywrightStackFixture fixture) : base(fixture)
    {
    }

    private async Task<IReadOnlyList<LocatorBoundingBoxResult>> ColumnBoxesAsync()
    {
        ILocator columns = Page.Locator("footer .foot-grid > *");
        int count = await columns.CountAsync();
        List<LocatorBoundingBoxResult> boxes = [];
        for (int index = 0; index < count; index++)
        {
            boxes.Add(await columns.Nth(index).RequireBoundingBoxAsync());
        }

        return boxes;
    }

    private ILocator PartnerLink() =>
        Page.GetByRole(AriaRole.Contentinfo).GetByRole(AriaRole.Link, new() { Name = PartnerName, Exact = true });

    private ILocator PartnerLogo() => PartnerLink().GetByRole(AriaRole.Img, new() { Name = PartnerName, Exact = true });

    private async Task OpenAsync(string path, int width, int height)
    {
        await Page.SetViewportSizeAsync(width, height);
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}{path}");
        await Page.WaitForFontsAsync();
    }
}
