using System.Diagnostics;
using System.Globalization;
using LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;
using Microsoft.Playwright;
using Shouldly;

namespace LotroKoniecDev.Frontend.E2E.Tests.Flows;

/// <summary>
/// #373: one quest all the way, from the admin's upload of the catalog to the file the players download (spec 0008).
/// A translator saves and the admin approves, because nobody will approve their own text (#1368).
/// </summary>
public sealed class CatalogQuestToPlayersFileTests : E2ETestBase
{
    private const string PolishName = "Ptak i dziecko";
    private const string PolishDescription = "Karczmarz szuka starego przepisu";

    private static readonly TimeSpan FileTimeout = TimeSpan.FromSeconds(30);

    private static readonly LocatorWaitForOptions LongWait = new() { Timeout = 30_000 };

    private string SearchAddress =>
        $"{Fixture.FrontendBaseUrl}/catalog?search={Uri.EscapeDataString(CatalogSeed.GoldenQuestName)}";

    [Fact]
    public async Task An_uploaded_quest_is_translated_and_approved_and_its_texts_reach_the_players_file()
    {
        // Arrange: a built file before the two reads, so the rebuild of the rows' own import cannot come after them.
        // A rebuild that an approval of another flow asked for ends while the translator signs up.
        await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        await Fixture.TranslationRows.EnsureSeededAsync(Page, Fixture.FrontendBaseUrl);
        TestUser translator = TestUser.CreateRandom();
        await using IBrowserContext translatorContext = await NewContextAsync();
        IPage translatorPage = await translatorContext.NewPageAsync();
        await AuthActions.RegisterAsync(translatorPage, Fixture, translator);
        await AuthActions.CompleteRegistrationAsync(translatorPage, Fixture, translator);
        await AuthActions.LoginAsync(translatorPage, Fixture, translator);
        await using IBrowserContext visitorContext = await NewContextAsync();
        await WaitForPlayersFileAsync(visitorContext, _ => true);
        await Page.GotoAsync(SearchAddress);
        await Page.GetByText("Znaleziono: 0", new() { Exact = true }).WaitForAsync(LongWait);
        string rowsBefore = await Fixture.ReadTranslationRowsFingerprintAsync();
        string buildTimeBefore = await Fixture.ReadPlayersFileBuildTimeAsync();

        // Act: the upload alone.
        await Fixture.Catalog.UploadAsync(Page, Fixture.FrontendBaseUrl, withGoldenQuest: true);
        string rowsAfterTheUpload = await Fixture.ReadTranslationRowsFingerprintAsync();

        // Act: the translator finds the quest and walks from its name to its description.
        await translatorPage.GotoAsync(SearchAddress);
        await translatorPage.GetByText("Znaleziono: 1", new() { Exact = true }).WaitForAsync(LongWait);
        string progressOnTheList = await translatorPage.Locator(".progress-caption").First.InnerTextAsync();
        await translatorPage.GetByRole(AriaRole.Link, new() { Name = CatalogSeed.GoldenQuestName, Exact = true }).ClickAsync();
        await translatorPage.GetByRole(AriaRole.Link, new() { Name = "Edytuj", Exact = true }).First.ClickAsync();
        await SaveAsync(translatorPage, "Name", PolishName);
        await translatorPage.GetByRole(AriaRole.Link, new() { Name = "Następny tekst →", Exact = true }).ClickAsync();
        await SaveAsync(translatorPage, "Description", PolishDescription);
        string place = await translatorPage.Locator(".catalog-path [aria-current]").InnerTextAsync();

        // Act: the admin approves both texts on the quest's page. The build time is read as late as it can be, because
        // a rebuild that the upload asked for would end some time after it.
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}/catalog/Quest/{CatalogSeed.GoldenQuestDid}");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Zaznacz gotowe (2)", Exact = true }).ClickAsync();
        await Page.GetByText("Zaznaczone teksty: 2.").WaitForAsync(LongWait);
        string buildTimeBeforeTheApproval = await Fixture.ReadPlayersFileBuildTimeAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Zatwierdź zaznaczone", Exact = true }).ClickAsync();
        await Page.GetByText("Zatwierdzono 2 tłumaczenia.", new() { Exact = true }).WaitForAsync(LongWait);
        string progressOnTheQuest = await Page.Locator(".entry-progress .progress-caption").First.InnerTextAsync();
        string playersFile = await WaitForPlayersFileAsync(
            visitorContext,
            file => file.Contains(PolishName, StringComparison.Ordinal) && file.Contains(PolishDescription, StringComparison.Ordinal));

        // Assert: the upload changed no row and built no file.
        rowsBefore.ShouldNotBeEmpty();
        rowsAfterTheUpload.ShouldBe(rowsBefore);
        buildTimeBefore.ShouldNotBeEmpty();
        buildTimeBeforeTheApproval.ShouldBe(buildTimeBefore);

        // Assert: the file holds the two approved texts of the quest, by GossipId, and not the other five.
        progressOnTheList.ShouldBe("Zatwierdzone: 0 z 7 (0%)");
        place.ShouldBe("Opis");
        progressOnTheQuest.ShouldBe("Zatwierdzone: 2 z 7 (29%)");
        RowsOfTheQuest(playersFile).ShouldBe(
        [
            $"620767095||54354734||{PolishDescription}||NULL||NULL||1",
            $"620767095||228870261||{PolishName}||NULL||NULL||1"
        ]);

        // Only the admin's pages: the translator's context has no listener.
        CspViolations.ShouldBeEmpty();
    }

    public CatalogQuestToPlayersFileTests(PlaywrightStackFixture fixture) : base(fixture)
    {
    }

    /// <summary>The rows without their last field, the digest of the English.</summary>
    private static IEnumerable<string> RowsOfTheQuest(string playersFile) =>
        playersFile
            .Split("\r\n")
            .Where(line => line.StartsWith(
                string.Create(CultureInfo.InvariantCulture, $"{CatalogSeed.GoldenQuestFileId}||"), StringComparison.Ordinal))
            .Select(line => line[..line.LastIndexOf("||", StringComparison.Ordinal)]);

    /// <summary>A browser of its own, signed in as nobody.</summary>
    private async Task<IBrowserContext> NewContextAsync()
    {
        IBrowserContext context = await Fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            IgnoreHTTPSErrors = true,
            ViewportSize = new ViewportSize { Width = 1366, Height = 900 }
        });
        context.SetDefaultTimeout(20_000);
        return context;
    }

    /// <summary>
    /// Waits for the English of this text first: after a link to another text, the old page with its field and its
    /// "saved" line can still be there.
    /// </summary>
    private async Task SaveAsync(IPage page, string englishStart, string polish)
    {
        await page.Locator(".editor-source", new() { HasTextString = $"{englishStart} of {Fixture.Catalog.GoldenQuestToken}" })
            .First
            .WaitForAsync(LongWait);
        await page.GetByLabel("Tłumaczenie polskie", new() { Exact = true }).FillAsync(polish);
        await page.GetByRole(AriaRole.Button, new() { Name = "Zapisz", Exact = true }).ClickAsync();
        await page.GetByText("Tłumaczenie zapisano.", new() { Exact = true }).WaitForAsync(LongWait);
    }

    /// <summary>
    /// Downloads the file until it is as expected (ADR-0021). No redirect is followed, so a download that
    /// asks for a sign-in is no answer.
    /// </summary>
    private async Task<string> WaitForPlayersFileAsync(IBrowserContext context, Func<string, bool> isReady)
    {
        Stopwatch waited = Stopwatch.StartNew();
        while (true)
        {
            await using IAPIResponse response = await context.APIRequest.GetAsync(
                $"{Fixture.FrontendBaseUrl}/download/polish.txt", new APIRequestContextOptions { MaxRedirects = 0 });
            string file = await response.TextAsync();
            if (response.Status == 200 && isReady(file))
            {
                return file;
            }

            if (waited.Elapsed > FileTimeout)
            {
                throw new TimeoutException(
                    $"The players' file was not as expected after {FileTimeout}. Last answer: {response.Status}\n{file}");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }
    }
}
