using System.Globalization;
using LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;
using Microsoft.Playwright;
using Shouldly;

namespace LotroKoniecDev.Frontend.E2E.Tests.Flows;

/// <summary>
/// The admin's upload of the catalog zip (#1952). Every flow sends the zip of <see cref="CatalogSeed"/>, because an
/// import replaces every quest, and the other catalog flows need these.
/// </summary>
public sealed class CatalogImportTests : E2ETestBase
{
    private const string PagePath = "/import-export";

    /// <summary>Long enough that the first request is still open when the second one would start.</summary>
    private static readonly TimeSpan AnswerDelay = TimeSpan.FromSeconds(2);

    private static readonly LocatorWaitForOptions LongWait = new() { Timeout = 30_000 };

    private ILocator Panel => Page.Locator("#catalog-import");

    private ILocator Form => Panel.Locator("form");

    private ILocator SubmitButton => Form.Locator("button[type=submit]");

    private ILocator Saved => Page.GetByText($"Zapisano katalog „{CatalogSeed.DatasetLabel}”.", new() { Exact = true });

    [Fact]
    public async Task The_admin_reads_why_a_file_was_refused_and_then_uploads_the_zip()
    {
        // Arrange: the rows first, so the counts can tell a text we have from one we do not have.
        await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        await Fixture.TranslationRows.EnsureSeededAsync(Page, Fixture.FrontendBaseUrl);
        await Page.GotoAsync(Fixture.FrontendBaseUrl + PagePath);
        await Page.GetByLabel("Etykieta danych", new() { Exact = true }).FillAsync(CatalogSeed.DatasetLabel);
        await Page.GetByLabel("Plik zip", new() { Exact = true }).SetInputFilesAsync(new FilePayload
        {
            Name = "companion.zip",
            MimeType = "application/zip",
            Buffer = "A text file under the name of a zip"u8.ToArray()
        });

        // Act
        await SubmitButton.ClickAsync();
        await Panel.GetByRole(AriaRole.Alert).WaitForAsync(LongWait);
        string refusal = await Panel.GetByRole(AriaRole.Alert).InnerTextAsync();
        string keptLabel = await Page.GetByLabel("Etykieta danych", new() { Exact = true }).InputValueAsync();
        await Fixture.Catalog.ChooseZipAsync(Page);
        await SubmitButton.ClickAsync();
        await Saved.WaitForAsync(LongWait);

        // Assert: the small quests name one text each, one of them a second one, and the two others name 6 and 4. The
        // entries of the start page name one each.
        int startPageQuests = Fixture.Catalog.StartPageEntries.Count(entry => entry.Kind == "quest");
        int startPageDeeds = Fixture.Catalog.StartPageEntries.Count(entry => entry.Kind == "deed");
        refusal.ShouldBe("To nie jest plik zip albo zip jest uszkodzony. Katalog został bez zmian.");
        keptLabel.ShouldBe(CatalogSeed.DatasetLabel);
        (await Panel.Locator("tbody tr").AllInnerTextsAsync()).Select(row => row.Split('\t').Select(cell => cell.Trim()))
            .ShouldBe(
            [
                [
                    "Zadania",
                    Number(CatalogSeed.Quests + 2 + startPageQuests),
                    Number(CatalogSeed.Quests + 11 + startPageQuests),
                    Number(CatalogSeed.Quests + 9 + startPageQuests),
                    "2"
                ],
                ["Czyny", Number(startPageDeeds), Number(startPageDeeds), Number(startPageDeeds), "0"]
            ]);
        (await Panel.Locator(".notice-list").CountAsync()).ShouldBe(0);
        new Uri(Page.Url).PathAndQuery.ShouldBe(PagePath);
        CspViolations.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_double_click_sends_the_zip_once()
    {
        // Arrange
        await OpenFilledFormAsync();
        PostWatch posts = await PostWatch.HoldAnswersAsync(Page, PagePath, AnswerDelay);

        // Act
        await SubmitButton.ClickTwiceLikeAPersonAsync();
        await Saved.WaitForAsync(LongWait);

        // Assert
        posts.PostsTo(PagePath).ShouldBe(1);
        posts.RouteFailures.ShouldBeEmpty();
        CspViolations.ShouldBeEmpty();
    }

    /// <summary>The Enter goes past the button, which takes no more clicks after the first one.</summary>
    [Fact]
    public async Task An_Enter_after_the_click_sends_nothing_more_and_the_button_says_that_the_work_goes_on()
    {
        // Arrange
        await OpenFilledFormAsync();
        await PressAndCancelTheSubmitAsync();

        // Act
        await Page.GetByLabel("Etykieta danych", new() { Exact = true }).PressAsync("Enter");

        // Assert
        (await Page.EvaluateAsync<int>("() => window.sentForms")).ShouldBe(1);
        (await SubmitButton.InnerTextAsync()).ShouldBe("Wgrywanie…");
        (await SubmitButton.GetAttributeAsync("class")).ShouldBe("btn btn-primary is-disabled");
        CspViolations.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_form_without_the_mark_is_sent_as_often_as_it_is_pressed()
    {
        // Arrange: the upload counts as the first submit.
        await OpenFilledFormAsync();
        await PressAndCancelTheSubmitAsync();
        ILocator signOut = Page.GetByRole(AriaRole.Button, new() { Name = Buttons.Logout, Exact = true });

        // Act
        await signOut.ClickAsync();
        await signOut.ClickAsync();

        // Assert
        (await Page.EvaluateAsync<int>("() => window.sentForms")).ShouldBe(3);
    }

    /// <summary>
    /// The page presses and stops by itself, because Playwright waits for the answer before it touches a page again.
    /// </summary>
    [Fact]
    public async Task A_stopped_upload_gets_its_button_back_and_keeps_the_chosen_file()
    {
        // Arrange
        await OpenFilledFormAsync();
        await PostWatch.HoldAnswersAsync(Page, PagePath, AnswerDelay);

        // Act
        await Page.EvaluateAsync(
            """
            () => {
                const button = document.querySelector('#catalog-import button[type=submit]');
                setTimeout(() => button.click(), 0);
                setTimeout(() => { window.busyLabel = button.textContent; window.stop(); }, 500);
            }
            """);
        await Page.WaitForFunctionAsync("() => window.busyLabel !== undefined");

        // Assert
        (await Page.EvaluateAsync<string>("() => window.busyLabel")).ShouldBe("Wgrywanie…");
        await ShouldBeReadyToSendAsync();
        (await Page.Locator("#catalog-file").EvaluateAsync<int>("input => input.files.length")).ShouldBe(1);
        CspViolations.ShouldBeEmpty();
    }

    /// <summary>
    /// The browser of this suite keeps no page in its cache, so the test fires the event of a page that comes back
    /// from it.
    /// </summary>
    [Fact]
    public async Task A_sent_form_brought_back_from_the_cache_gets_its_button_back()
    {
        // Arrange
        await OpenFilledFormAsync();
        await PressAndCancelTheSubmitAsync();
        string busyLabel = await SubmitButton.InnerTextAsync();

        // Act
        await Page.EvaluateAsync("() => window.dispatchEvent(new PageTransitionEvent('pageshow', { persisted: true }))");

        // Assert
        busyLabel.ShouldBe("Wgrywanie…");
        await ShouldBeReadyToSendAsync();
    }

    /// <summary>Blazor keeps the form's element here and draws the page into it.</summary>
    [Fact]
    public async Task A_sent_form_that_Blazor_draws_again_gets_its_button_back()
    {
        // Arrange
        await OpenFilledFormAsync();
        await PressAndCancelTheSubmitAsync();
        string busyLabel = await SubmitButton.InnerTextAsync();

        // Act
        await Page.GetByRole(AriaRole.Link, new() { Name = "Import / Eksport", Exact = true }).ClickAsync();
        await Form.And(Page.Locator("form:not([data-sent])")).WaitForAsync(LongWait);

        // Assert
        busyLabel.ShouldBe("Wgrywanie…");
        await ShouldBeReadyToSendAsync();
    }

    public CatalogImportTests(PlaywrightStackFixture fixture) : base(fixture)
    {
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private async Task OpenFilledFormAsync()
    {
        await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        await Fixture.TranslationRows.EnsureSeededAsync(Page, Fixture.FrontendBaseUrl);
        await Page.GotoAsync(Fixture.FrontendBaseUrl + PagePath);
        await Fixture.Catalog.ChooseZipAsync(Page);
    }

    /// <summary>
    /// The window hears the event after the document, where our script listens. So it counts the submits our script
    /// let through, and cancels them.
    /// </summary>
    private async Task PressAndCancelTheSubmitAsync()
    {
        await Page.EvaluateAsync(
            """
            () => {
                window.sentForms = 0;
                window.addEventListener('submit', event => {
                    if (!event.defaultPrevented) { window.sentForms++; }
                    event.preventDefault();
                });
            }
            """);
        await SubmitButton.ClickAsync();
    }

    private async Task ShouldBeReadyToSendAsync()
    {
        (await SubmitButton.InnerTextAsync()).ShouldBe("Wgraj katalog");
        (await SubmitButton.GetAttributeAsync("class")).ShouldBe("btn btn-primary");
        (await Form.GetAttributeAsync("data-sent")).ShouldBeNull();
    }
}
