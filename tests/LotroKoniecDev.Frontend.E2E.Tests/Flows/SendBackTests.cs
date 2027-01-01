using System.Globalization;
using LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;
using Microsoft.Playwright;
using Shouldly;

namespace LotroKoniecDev.Frontend.E2E.Tests.Flows;

/// <summary>
/// #1345: a reviewer sends texts back with a reason and their author corrects them. It takes two people, because
/// nobody sends back their own text, so each flow registers an author of its own. Each flow works on its own rows of
/// the shared seed (<see cref="TranslationRowsSeed"/>).
/// </summary>
public sealed class SendBackTests : E2ETestBase
{
    private const string Reason = "Ustalony termin to „Elf wysokiego rodu”.";

    private static readonly LocatorWaitForOptions LongWait = new() { Timeout = 30_000 };

    [Fact]
    public async Task Two_texts_go_back_at_once_and_their_author_reads_why_and_corrects_one()
    {
        // Arrange
        await using IBrowserContext authorContext = await SignInANewAuthorAsync();
        IPage author = authorContext.Pages.Single();
        await SaveAsync(author, row: 1, "Wysoki elf");
        await SaveAsync(author, row: 2, "Topór");
        await Page.SetViewportSizeAsync(390, 844);

        // Act: from the list, by its link, with no tick.
        await Page.GotoAsync(ListAddress());
        await Page.GetByRole(AriaRole.Link, new() { Name = "Odsyłanie z powodem", Exact = true }).ClickAsync();
        await ReasonField(1).FillAsync(Reason);
        await ReasonField(2).FillAsync("Literówka");
        int[] widths = await Page.EvaluateAsync<int[]>(
            "() => [document.documentElement.scrollWidth, document.documentElement.clientWidth]");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Odeślij z powodem", Exact = true }).ClickAsync();
        await Page.GetByText("Odesłano 2 tłumaczenia.", new() { Exact = true }).WaitForAsync(LongWait);

        // Act: the author finds the two rows with the filter and opens the first one.
        await author.GotoAsync(ListAddress("&status=Rejected&mine=true"));
        await author.GetByText("Znaleziono: 2", new() { Exact = true }).WaitForAsync(LongWait);
        await author.GotoAsync(await EditorAddressAsync(author, row: 1));
        await author.GetByText("Tekst odesłany do poprawy", new() { Exact = true }).WaitForAsync(LongWait);
        string reasonOnThePage = await author.Locator(".editor-sent-back .rejection-reason").InnerTextAsync();
        string textInTheField = await PolishField(author).InputValueAsync();
        await PolishField(author).FillAsync("Elf wysokiego rodu");
        await author.GetByRole(AriaRole.Button, new() { Name = "Zapisz", Exact = true }).ClickAsync();
        await author.GetByText("Tłumaczenie zapisano.", new() { Exact = true }).WaitForAsync(LongWait);

        // Assert
        int contentWidth = widths[0];
        int windowWidth = widths[1];
        contentWidth.ShouldBeLessThanOrEqualTo(windowWidth);
        reasonOnThePage.ShouldBe($"Powód: {Reason}");
        textInTheField.ShouldBe("Wysoki elf");
        await author.GotoAsync(ListAddress("&status=Rejected&mine=true"));
        await author.GetByText("Znaleziono: 1", new() { Exact = true }).WaitForAsync(LongWait);
        CspViolations.ShouldBeEmpty();
    }

    [Fact]
    public async Task Back_brings_a_typed_reason_back_only_while_the_same_text_waits()
    {
        // Arrange
        await using IBrowserContext authorContext = await SignInANewAuthorAsync();
        IPage author = authorContext.Pages.Single();
        await SaveAsync(author, row: 3, "Pierwszy tekst");
        await Page.GotoAsync(await EditorAddressAsync(Page, row: 3));
        await OpenTheFormAsync();
        await EditorReasonField().FillAsync("Niewysłany powód");

        // Act: nothing changed, then the author saves a newer text.
        await LeaveAndGoBackAsync();
        string reasonWhileTheTextIsTheSame = await EditorReasonField().InputValueAsync();
        await SaveAsync(author, row: 3, "Drugi tekst");
        await LeaveAndGoBackAsync();

        // Assert: the first value proves that this browser gives a text back at all.
        reasonWhileTheTextIsTheSame.ShouldBe("Niewysłany powód");
        (await EditorReasonField().InputValueAsync()).ShouldBeEmpty();
        (await PolishField(Page).InputValueAsync()).ShouldBe("Drugi tekst");
    }

    public SendBackTests(PlaywrightStackFixture fixture) : base(fixture)
    {
    }

    private static ILocator PolishField(IPage page) =>
        page.GetByLabel("Tłumaczenie polskie", new() { Exact = true });

    private ILocator EditorReasonField() =>
        Page.GetByLabel("Powód odesłania (najwyżej 1000 znaków)", new() { Exact = true });

    private ILocator ReasonField(int row) =>
        Page.GetByLabel(
            string.Create(
                CultureInfo.InvariantCulture,
                $"Powód odesłania (najwyżej 1000 znaków), FileId {TranslationRowsSeed.SendBackFileId}, GossipId {row}"),
            new() { Exact = true });

    private string ListAddress(string filters = "") =>
        $"{Fixture.FrontendBaseUrl}/translations?search={Fixture.TranslationRows.SendBackToken}{filters}";

    /// <summary>The admin signs in on the test's own page, which seeds the rows, and the author in a browser of their own.</summary>
    private async Task<IBrowserContext> SignInANewAuthorAsync()
    {
        await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        await Fixture.TranslationRows.EnsureSeededAsync(Page, Fixture.FrontendBaseUrl);

        IBrowserContext context = await Fixture.Browser.NewContextAsync(new BrowserNewContextOptions { IgnoreHTTPSErrors = true });
        context.SetDefaultTimeout(20_000);
        IPage page = await context.NewPageAsync();
        TestUser author = TestUser.CreateRandom();
        await AuthActions.RegisterAsync(page, Fixture, author);
        await AuthActions.ConfirmEmailAsync(page, Fixture, author);
        await AuthActions.LoginAsync(page, Fixture, author);
        return context;
    }

    private async Task<string> EditorAddressAsync(IPage page, int row)
    {
        string search = Uri.EscapeDataString($"Row {row:00} of {Fixture.TranslationRows.SendBackToken}");
        await page.GotoAsync($"{Fixture.FrontendBaseUrl}/translations?search={search}");
        string href = (await page.GetByRole(AriaRole.Link, new() { Name = "Edytuj", Exact = true }).GetAttributeAsync("href"))
            .ShouldNotBeNull();
        return new Uri(new Uri(Fixture.FrontendBaseUrl), href).AbsoluteUri;
    }

    private async Task SaveAsync(IPage page, int row, string text)
    {
        await page.GotoAsync(await EditorAddressAsync(page, row));
        await PolishField(page).FillAsync(text);
        await page.GetByRole(AriaRole.Button, new() { Name = "Zapisz", Exact = true }).ClickAsync();
        await page.GetByText("Tłumaczenie zapisano.", new() { Exact = true }).WaitForAsync(LongWait);
    }

    private Task OpenTheFormAsync() =>
        Page.GetByText("Odeślij do poprawy", new() { Exact = true }).ClickAsync();

    /// <summary>Full page loads: a link inside the site is patched by Blazor's script, which drops a typed text.</summary>
    private async Task LeaveAndGoBackAsync()
    {
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}/terms");
        await Page.GoBackAsync(new() { WaitUntil = WaitUntilState.Load });
        await EditorReasonField().WaitForAsync(new() { State = WaitForSelectorState.Attached, Timeout = 30_000 });
    }
}
