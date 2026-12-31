using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.RegularExpressions;
using LotroKoniecDev.Frontend.Tests.Integration.Shared;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Discovery;
using LotroKoniecDev.TranslationSystem.Contracts.GameVersions;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.Frontend.Tests.Integration.Tests.ImportExport;

/// <summary>
/// The real form post of the catalog upload (#1952) against a stubbed API. bUnit cannot bind the posted file and
/// never looks a form up by its name.
/// </summary>
public sealed partial class CatalogImportTests : IClassFixture<ProductionFrontendFactory>
{
    private const string TmsOrigin = "https://tms.staging.invalid";
    private const string GameVersionsHref = $"{TmsOrigin}/advertised/game-versions";
    private const string CatalogImportHref = $"{TmsOrigin}/advertised/catalog-import";
    private const string PagePath = "/import-export";

    /// <summary>The name ASP.NET Core gives the typed client, which is internal to the Frontend.</summary>
    private const string TranslationSystemClientName = "ITranslationSystemClient";

    private readonly ProductionFrontendFactory _factory;

    [Fact]
    public async Task Post_WhenTheImportSucceeds_ShowsTheCountsAndTheWarningsWithNoRedirectAndNoCallAfterIt()
    {
        // Arrange
        StubTranslationSystem translationSystem = new()
        {
            ImportAnswer = StubAnswers.HateoasJson(new CatalogImportSummary(
                "Łotr 50.4",
                [new CatalogKindImportSummary("Quest", Entries: 111, Slots: 225, MatchedSlots: 203, DanglingSlots: 22)],
                [
                    new CatalogImportWarning(
                        CatalogImportWarningCodes.RecordWithoutTexts, "Known English.", "quests.xml", 3, 1879048195, [])
                ]))
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync(PagePath);

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(CatalogPost(antiforgeryToken, "Łotr 50.4"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Zapisano katalog „Łotr 50.4”.");
        TableCells().Matches(page).Select(match => match.Groups["text"].Value).ShouldBe(["Zadania", "111", "225", "203", "22"]);
        page.ShouldContain("quests.xml: pominięto wpisy bez tekstów. Liczba: 3, pierwsze ID: 1879048195.");
        page.ShouldNotContain("Known English.");
        LabelInput().Match(page).Value.ShouldNotContain("Łotr 50.4");
        translationSystem.Calls.Last().ShouldBe($"POST {CatalogImportHref}");
        string upload = translationSystem.Uploads.ShouldHaveSingleItem();
        upload.ShouldContain("name=datasetLabel\r\n\r\nŁotr 50.4\r\n");
        upload.ShouldContain("name=file; filename=catalog.zip");
        upload.ShouldContain("zip bytes");
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("a\\\"b.zip")]
    [InlineData("zażółć gęślą.zip")]
    public async Task Post_WhateverTheFileIsCalled_SendsItUnderOurOwnName(string fileName)
    {
        // Arrange
        StubTranslationSystem translationSystem = new()
        {
            ImportAnswer = StubAnswers.HateoasJson(new CatalogImportSummary("Update 50.4", [], []))
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync(PagePath);

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            CatalogPost(antiforgeryToken, "Update 50.4", fileName: fileName));

        // Assert
        WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync()).ShouldContain("Zapisano katalog „Update 50.4”.");
        translationSystem.Uploads.ShouldHaveSingleItem().ShouldContain("name=file; filename=catalog.zip");
    }

    [Fact]
    public async Task Post_WhenTheZipIsRefused_ShowsTheReasonInThePanelAndKeepsTheLabel()
    {
        // Arrange
        StubTranslationSystem translationSystem = new()
        {
            ImportAnswer = Refusal(
                HttpStatusCode.UnprocessableEntity,
                "CatalogImport.ParseFailed",
                "The first ones:\nquests.xml: Broken. (line 2)\ndeeds.xml: Broken. (line 7)")
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync(PagePath);

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(CatalogPost(antiforgeryToken, "Update 50.4"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("W plikach z zipa są błędy. Katalog został bez zmian.");
        page.ShouldContain("quests.xml: Broken. (line 2)\ndeeds.xml: Broken. (line 7)");
        page.ShouldNotContain("Zapisano katalog");
        string label = LabelInput().Match(page).Value;
        label.ShouldContain("value=\"Update 50.4\"");
        label.ShouldNotContain("aria-invalid");
        page.ShouldNotContain("catalog-label-error");
    }

    [Theory]
    [InlineData("CompanionDataset.Label.NullOrEmpty", " ", "Podaj etykietę danych.")]
    [InlineData("CompanionDataset.Label.LongerThanAllowed", "Update 50.4", "Etykieta jest za długa. Może mieć najwyżej 100 znaków.")]
    public async Task Post_WhenTheLabelIsRefused_ShowsTheMessageOnceAtItsFieldAndKeepsWhatWasTyped(
        string errorCode,
        string typed,
        string expectedMessage)
    {
        // Arrange
        StubTranslationSystem translationSystem = new()
        {
            ImportAnswer = Refusal(HttpStatusCode.BadRequest, errorCode, "English.")
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync(PagePath);

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(CatalogPost(antiforgeryToken, typed));

        // Assert
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        string label = LabelInput().Match(page).Value;
        label.ShouldContain("aria-invalid=\"true\"");
        label.ShouldContain("aria-describedby=\"catalog-label-error catalog-label-hint\"");
        label.ShouldContain($"value=\"{typed}\"");
        LabelError().Match(page).Value.ShouldContain(expectedMessage);
        Regex.Count(page, Regex.Escape(expectedMessage)).ShouldBe(1);
    }

    [Fact]
    public async Task Post_WithNoLabelField_SendsAnEmptyLabelAndShowsTheRefusalAtItsField()
    {
        // Arrange: a browser always sends the field, but anything can post this form.
        StubTranslationSystem translationSystem = new()
        {
            ImportAnswer = Refusal(HttpStatusCode.BadRequest, "CompanionDataset.Label.NullOrEmpty", "English.")
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync(PagePath);

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(CatalogPost(antiforgeryToken, label: null));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        translationSystem.Uploads.ShouldHaveSingleItem().ShouldContain("name=datasetLabel\r\n\r\n\r\n");
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        LabelError().Match(page).Value.ShouldContain("Podaj etykietę danych.");
    }

    [Fact]
    public async Task Post_WhenTheApiFindsTheFileTooLarge_ShowsThatInThePanel()
    {
        // Arrange: the API has a limit of its own, which can be lower than the website's.
        StubTranslationSystem translationSystem = new()
        {
            ImportAnswer = Refusal(HttpStatusCode.RequestEntityTooLarge, "Http.PayloadTooLarge", "English.")
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync(PagePath);

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(CatalogPost(antiforgeryToken, "Update 50.4"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Wysyłany plik jest za duży.");
        page.ShouldNotContain("Zapisano katalog");
    }

    [Fact]
    public async Task Post_WhenTheWebsiteHasNoTextForTheAnswer_SaysThatTheImportFailed()
    {
        // Arrange: a status with no Polish text of its own, and no body.
        StubTranslationSystem translationSystem = new()
        {
            ImportAnswer = new HttpResponseMessage(HttpStatusCode.InsufficientStorage)
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync(PagePath);

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(CatalogPost(antiforgeryToken, "Update 50.4"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Nie udało się zaimportować katalogu.");
    }

    [Fact]
    public async Task Post_WithAnEmptyFile_AsksForAZipAndSendsNothing()
    {
        // Arrange: the browser's own check takes any chosen file, a file of 0 bytes too.
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync(PagePath);

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(CatalogPost(antiforgeryToken, "Update 50.4", []));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Wybierz plik zip do wgrania.");
        LabelInput().Match(page).Value.ShouldContain("value=\"Update 50.4\"");
        translationSystem.Uploads.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Post_WhenTheApiOffersNoCatalogImport_SaysThatNothingWasImportedAndSendsNothing(bool serviceDocumentFails)
    {
        // Arrange: a role that changed while the page was open, and an API that is down.
        StubTranslationSystem translationSystem = new()
        {
            OffersTheCatalogImport = false,
            ServiceDocumentFailure = serviceDocumentFails ? HttpStatusCode.ServiceUnavailable : null
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(CatalogPost(antiforgeryToken, "Update 50.4"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("<h1>Import / Eksport</h1>");
        MissingLinkAlert().Match(page).Value.ShouldContain("Niczego nie zaimportowano.");
        page.ShouldContain("Otwórz „Import / Eksport” jeszcze raz z menu");
        LabelInput().IsMatch(page).ShouldBeFalse();
        translationSystem.Uploads.ShouldBeEmpty();
        page.Contains("Usługa jest chwilowo niedostępna.", StringComparison.Ordinal).ShouldBe(serviceDocumentFails);
    }

    [Fact]
    public async Task Post_OfATextImport_WhenTheServiceDocumentFails_SaysNothingAboutTheCatalog()
    {
        // Arrange: the text about the catalog sends the admin to a section they did not use.
        StubTranslationSystem translationSystem = new() { ServiceDocumentFailure = HttpStatusCode.ServiceUnavailable };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(StubAnswers.ImportPost(antiforgeryToken, Guid.NewGuid()));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Usługa jest chwilowo niedostępna.");
        page.ShouldNotContain("Niczego nie zaimportowano.");
    }

    [Fact]
    public async Task Get_WhenTheServiceDocumentFails_AsksForItOnceAndNeverForTheVersions()
    {
        // Arrange: a 404 is not tried again, so each call of the page is one entry.
        StubTranslationSystem translationSystem = new() { ServiceDocumentFailure = HttpStatusCode.NotFound };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(PagePath);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        page.ShouldNotContain("Niczego nie zaimportowano.");
        translationSystem.Calls.ShouldBe([$"GET {TmsOrigin}/"]);
    }

    [Fact]
    public async Task Get_FromTheRedirectAfterATextImport_DrawsACatalogFormThatLeavesTheOldSummaryBehind()
    {
        // Arrange: only the real host writes an action into a form that has none, so only it can show which one wins.
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync($"{PagePath}?summary=left-over");

        // Assert
        Match form = CatalogForm().Match(await response.Content.ReadAsStringAsync());
        form.Success.ShouldBeTrue();
        form.Value.ShouldContain("action=\"/import-export#catalog-import\"");
        form.Value.ShouldNotContain("summary");
    }

    [Fact]
    public async Task Get_ThePage_LoadsTheSubmitOnceScriptFromOneDeferredFile()
    {
        // Arrange
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(PagePath);
        Match tag = SubmitOnceScriptTag().Matches(await response.Content.ReadAsStringAsync()).ShouldHaveSingleItem();
        using HttpResponseMessage script = await browser.GetAsync($"/{tag.Groups["src"].Value}");

        // Assert
        tag.Value.ShouldContain(" defer");
        script.StatusCode.ShouldBe(HttpStatusCode.OK);
        script.Content.Headers.ContentType.ShouldNotBeNull().MediaType.ShouldBe("text/javascript");
        (await script.Content.ReadAsStringAsync()).ShouldContain("data-submit-once");
    }

    public CatalogImportTests(ProductionFrontendFactory factory)
    {
        _factory = factory;
    }

    [GeneratedRegex("""<td[^>]*>(?<text>[^<]*)</td>""")]
    private static partial Regex TableCells();

    [GeneratedRegex("""<input id="catalog-label"[^>]*>""")]
    private static partial Regex LabelInput();

    [GeneratedRegex("""<div id="catalog-label-error".*?</div>""", RegexOptions.Singleline)]
    private static partial Regex LabelError();

    [GeneratedRegex("""<div class="error-message" role="alert" id="catalog-import">.*?</p>""", RegexOptions.Singleline)]
    private static partial Regex MissingLinkAlert();

    [GeneratedRegex("""<form\b[^>]*\bdata-submit-once\b[^>]*>""")]
    private static partial Regex CatalogForm();

    /// <summary>The tag with the file's fingerprint in its name, so a changed file is never read from an old cache.</summary>
    [GeneratedRegex("""<script\b[^>]*\bsrc="(?<src>js/submit-once\.[a-z0-9]+\.js)"[^>]*>""")]
    private static partial Regex SubmitOnceScriptTag();

    private WebApplicationFactory<Program> CreateHost(StubTranslationSystem translationSystem) =>
        _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddHttpClient(TranslationSystemClientName)
                .ConfigurePrimaryHttpMessageHandler(() => translationSystem)));

    private static HttpRequestMessage CatalogPost(
        string antiforgeryToken,
        string? label,
        byte[]? file = null,
        string fileName = "companion.zip")
    {
        ByteArrayContent zip = new(file ?? "zip bytes"u8.ToArray());
        zip.Headers.ContentType = new MediaTypeHeaderValue("application/zip");

        // Written by hand, because the content's own Add refuses some of the names a browser sends.
        zip.Headers.TryAddWithoutValidation(
            "Content-Disposition", $"form-data; name=\"CatalogInput.File\"; filename=\"{fileName}\"");

        MultipartFormDataContent content = new()
        {
            { new StringContent("catalog-import"), "_handler" },
            { new StringContent(antiforgeryToken), "__RequestVerificationToken" },
            zip
        };

        // As a browser does. The default is Latin-1, which has no Polish letters.
        content.HeaderEncodingSelector = static (_, _) => Encoding.UTF8;

        if (label is not null)
        {
            content.Add(new StringContent(label), "CatalogInput.Label");
        }

        return new HttpRequestMessage(HttpMethod.Post, PagePath) { Content = content };
    }

    private static HttpResponseMessage Refusal(HttpStatusCode status, string errorCode, string detail) =>
        new(status)
        {
            Content = JsonContent.Create(
                new Dictionary<string, object?>
                {
                    ["title"] = "Refused",
                    ["detail"] = detail,
                    ["status"] = (int)status,
                    ["errorCode"] = errorCode
                },
                mediaType: new MediaTypeHeaderValue("application/problem+json"))
        };

    private sealed class StubTranslationSystem : HttpMessageHandler
    {
        private readonly ConcurrentQueue<string> _calls = new();
        private readonly ConcurrentQueue<string> _uploads = new();

        public bool OffersTheCatalogImport { get; init; } = true;

        public HttpStatusCode? ServiceDocumentFailure { get; init; }

        public HttpResponseMessage ImportAnswer { get; init; } = new(HttpStatusCode.NotFound);

        /// <summary>In order, each as its method and its address.</summary>
        public IReadOnlyList<string> Calls => [.. _calls];

        public IReadOnlyList<string> Uploads => [.. _uploads];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Uri uri = request.RequestUri ?? throw new InvalidOperationException("A call with no address.");
            _calls.Enqueue($"{request.Method} {uri.AbsoluteUri}");

            if (request.Content is MultipartFormDataContent upload)
            {
                _uploads.Enqueue(await upload.ReadAsStringAsync(cancellationToken));
            }

            return uri.AbsoluteUri switch
            {
                $"{TmsOrigin}/" when ServiceDocumentFailure is { } failure => new HttpResponseMessage(failure),
                $"{TmsOrigin}/" => StubAnswers.HateoasJson(ServiceDocument()),
                GameVersionsHref => StubAnswers.HateoasJson(new CollectionResponse<GameVersionResponse> { Items = [] }),
                CatalogImportHref when request.Method == HttpMethod.Post => ImportAnswer,
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
        }

        private DiscoveryResponse ServiceDocument()
        {
            List<LinkDto> links =
            [
                new(GameVersionsHref, Rels.GameVersions, "GET"),
                new($"{TmsOrigin}/advertised/contributions", Rels.ContributionDataExport, "GET")
            ];
            if (OffersTheCatalogImport)
            {
                links.Add(new LinkDto(CatalogImportHref, Rels.CatalogImport, "POST"));
            }

            return new DiscoveryResponse("tms") { Links = links };
        }
    }
}
