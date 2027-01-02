using System.Globalization;
using System.Text.RegularExpressions;
using LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;
using Microsoft.Playwright;
using Shouldly;

namespace LotroKoniecDev.Frontend.E2E.Tests.Flows;

/// <summary>
/// #1544: the list's "Zapisane przez" column and the editor's lines name who saved a text. A username may have
/// 150 letters and no place to break, so only a browser with the real fonts shows whether it widens the
/// table or runs out of the editor's panel. The widest list is the admin's: the checkbox column, and a row
/// with both badges ("Poprawka czeka"). An author with a 150-letter name saves both rows of its own seed group
/// (<see cref="TranslationRowsSeed"/>), the admin approves the second, and the author saves it again.
/// </summary>
public sealed class AuthorNameLayoutTests : E2ETestBase
{
    private const int NameLength = 150;
    private const string PageSize = "25";

    private static readonly LocatorWaitForOptions LongWait = new() { Timeout = 30_000 };

    [Theory]
    [InlineData(1366)]
    [InlineData(1920)]
    public async Task A_long_author_name_is_cut_and_the_list_does_not_scroll_sideways(int width)
    {
        // Arrange
        TestUser author = LongNamedAuthor();
        await EnsureAChangeWaitsAsync(author);
        await Page.SetViewportSizeAsync(width, 900);
        await OpenListAsync();

        // Act
        ILocator name = RowWithGossipId(2).Locator("td.col-author span.author-name");
        double[] box = await name.EvaluateAsync<double[]>(
            "name => [name.getBoundingClientRect().width, parseFloat(getComputedStyle(name).maxWidth), name.scrollWidth, name.clientWidth]");
        double[] table = await Page.Locator(".table-wrap").EvaluateAsync<double[]>(
            "wrap => [wrap.scrollWidth, wrap.clientWidth]");

        // Assert
        (await RowWithGossipId(2).Locator("td.col-status").InnerTextAsync()).ShouldContain("Poprawka czeka");
        (await name.TextContentAsync()).ShouldBe(author.Username);
        (await name.GetAttributeAsync("title")).ShouldBe(author.Username);
        double nameWidth = box[0];
        double nameMaxWidth = box[1];
        nameWidth.ShouldBeLessThanOrEqualTo(nameMaxWidth + 0.5);
        double nameScrollWidth = box[2];
        double nameClientWidth = box[3];
        nameScrollWidth.ShouldBeGreaterThan(nameClientWidth);
        double tableScrollWidth = table[0];
        double tableClientWidth = table[1];
        tableScrollWidth.ShouldBeLessThanOrEqualTo(tableClientWidth);
    }

    [Fact]
    public async Task A_long_author_name_wraps_inside_the_editors_Polish_panel()
    {
        // Arrange: the row has a live text and a waiting one, both by the long-named author.
        TestUser author = LongNamedAuthor();
        await EnsureAChangeWaitsAsync(author);
        await Page.SetViewportSizeAsync(1366, 900);
        await OpenListAsync();

        // Act
        await RowWithGossipId(2).GetByRole(AriaRole.Link, new() { Name = "Edytuj", Exact = true }).ClickAsync();
        ILocator lines = Page.Locator(".editor-proposal-author");
        await lines.First.WaitForAsync(LongWait);
        LocatorBoundingBoxResult panel = await Page.Locator(".editor-grid > section.panel").Last.RequireBoundingBoxAsync();
        IReadOnlyList<ILocator> authorLines = await lines.AllAsync();

        // Assert
        authorLines.Count.ShouldBe(2);
        foreach (ILocator line in authorLines)
        {
            (await line.InnerTextAsync()).ShouldContain(author.Username);
            LocatorBoundingBoxResult box = await line.RequireBoundingBoxAsync();
            (box.X + box.Width).ShouldBeLessThanOrEqualTo(panel.X + panel.Width);
            (await line.EvaluateAsync<bool>("line => line.scrollWidth <= line.clientWidth")).ShouldBeTrue();
        }
    }

    public AuthorNameLayoutTests(PlaywrightStackFixture fixture) : base(fixture)
    {
    }

    /// <summary>Letters and digits only, as the username rule allows, from this stack's own token.</summary>
    private TestUser LongNamedAuthor()
    {
        string token = Fixture.TranslationRows.AuthorColumnToken;
        string username = string.Concat(Enumerable.Repeat(token, NameLength / token.Length + 1))[..NameLength];
        return TestUser.Create(username, $"{token}@example.com", TestUser.ComposePassword("Author"));
    }

    /// <summary>
    /// The first test on a stack builds the state, the next one finds it: the author registers in a browser of
    /// its own and saves both rows, the admin approves the second, and the author saves it again.
    /// </summary>
    private async Task EnsureAChangeWaitsAsync(TestUser author)
    {
        await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        await Fixture.TranslationRows.EnsureSeededAsync(Page, Fixture.FrontendBaseUrl);
        await OpenListAsync();
        // The text, not innerText: the badges are upper case on screen.
        string? status = await RowWithGossipId(2).Locator("td.col-status").TextContentAsync();
        if (status?.Contains("Poprawka czeka", StringComparison.Ordinal) == true)
        {
            return;
        }

        await using IBrowserContext authorContext = await Fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            IgnoreHTTPSErrors = true,
            ViewportSize = new ViewportSize { Width = 1366, Height = 900 }
        });
        authorContext.SetDefaultTimeout(20_000);
        IPage authorPage = await authorContext.NewPageAsync();
        await AuthActions.RegisterAsync(authorPage, Fixture, author);
        await AuthActions.CompleteRegistrationAsync(authorPage, Fixture, author);
        await AuthActions.LoginAsync(authorPage, Fixture, author);

        await OpenListAsync(authorPage);
        await SaveInPlaceAsync(authorPage, gossipId: 1, "Pierwszy tekst");
        await SaveInPlaceAsync(authorPage, gossipId: 2, "Tekst w grze");

        await OpenListAsync();
        await RowWithGossipId(2).GetByRole(AriaRole.Checkbox).CheckAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Zatwierdź zaznaczone", Exact = true }).ClickAsync();
        await Page.GetByText("Zatwierdzono 1 tłumaczenie.", new() { Exact = false }).WaitForAsync(LongWait);

        await OpenListAsync(authorPage);
        await SaveInPlaceAsync(authorPage, gossipId: 2, "Poprawka");
    }

    private Task OpenListAsync() =>
        OpenListAsync(Page);

    private async Task OpenListAsync(IPage page)
    {
        await page.GotoAsync($"{Fixture.FrontendBaseUrl}/translations");
        await page.GetByLabel("Wyszukaj", new() { Exact = true }).FillAsync(Fixture.TranslationRows.AuthorColumnToken);
        await page.GetByLabel("Na stronie", new() { Exact = true }).SelectOptionAsync(PageSize);
        await page.GetByRole(AriaRole.Button, new() { Name = "Filtruj", Exact = true }).ClickAsync();
        await page.GetByText("Strona 1 z 1", new() { Exact = true }).WaitForAsync(LongWait);
    }

    private ILocator RowWithGossipId(int gossipId) =>
        RowWithGossipId(Page, gossipId);

    /// <summary>The row by its GossipId cell, as the list's other flows find it.</summary>
    private static ILocator RowWithGossipId(IPage page, int gossipId) =>
        page.Locator("table.data-table tbody tr:not(.row-note)").Filter(new LocatorFilterOptions
        {
            Has = page.Locator("td.col-num", new PageLocatorOptions
            {
                HasTextRegex = new Regex(string.Create(CultureInfo.InvariantCulture, $"^{gossipId}$"))
            })
        });

    private static async Task SaveInPlaceAsync(IPage page, int gossipId, string text)
    {
        ILocator row = RowWithGossipId(page, gossipId);
        await row.GetByText("Edytuj tutaj", new() { Exact = true }).ClickAsync();
        await row.GetByLabel(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Tłumaczenie polskie, FileId {TranslationRowsSeed.AuthorColumnFileId}, GossipId {gossipId}"),
                new() { Exact = true })
            .FillAsync(text);
        await row.GetByRole(AriaRole.Button, new() { Name = "Zapisz", Exact = true }).ClickAsync();
        await page.WaitForURLAsync(url => url.Contains("savedRow=", StringComparison.Ordinal), new() { Timeout = 30_000 });
        await page.GetByText("Tłumaczenie zapisano.", new() { Exact = false }).First.WaitForAsync(LongWait);
    }
}
