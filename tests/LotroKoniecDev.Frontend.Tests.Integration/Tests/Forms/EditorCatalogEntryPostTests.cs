using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using LotroKoniecDev.Frontend.Tests.Integration.Shared;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Discovery;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using AuthDiscoveryResponse = LotroKoniecDev.AuthSystem.Contracts.Discovery.DiscoveryResponse;

namespace LotroKoniecDev.Frontend.Tests.Integration.Tests.Forms;

/// <summary>
/// The posts of an editor that was opened from a catalog entry (#371): the text that comes next in the entry, the way
/// back after the last one, and the entry and the catalog list that every redirect keeps. The same buttons on a row of
/// the translation list are in <see cref="EditorSaveAndNextTests"/>.
/// </summary>
public sealed partial class EditorCatalogEntryPostTests : IClassFixture<ProductionFrontendFactory>
{
    private const string TmsOrigin = "https://tms.staging.invalid";
    private const string AuthOrigin = "https://auth.staging.invalid";
    private const string RowId = "3f2504e0-4f89-41d3-9a0c-0305e82c3302";
    private const string NextRowId = "3f2504e0-4f89-41d3-9a0c-0305e82c3303";
    private const string LiveProposalId = "0193c4a1-2b3c-7d4e-8f50-61728394a5b8";
    private const int Did = 1879048439;
    private const int FileId = 620756992;
    private const long GossipId = 1003;
    private const string SourceText = "Hello.";
    private const string StoredText = "Cześć.";

    private const string CollectionAddress = $"{TmsOrigin}/advertised/translations";
    private const string RowAddress = $"{CollectionAddress}/{RowId}";
    private const string UpsertAddress = $"{TmsOrigin}/advertised/upsert";
    private const string PanelAddress = $"{TmsOrigin}/advertised/same-source-text";
    private const string EntryAddress = $"{TmsOrigin}/advertised/entry-of-the-membership";

    /// <summary>The state of the catalog list, as the entry's page writes it into "Edytuj".</summary>
    private const string CatalogState = "category=Shire&search=Bird&progress=InProgress&sort=name&page=3&pageSize=25";

    private const string EntryState = $"entry=Quest%2F1879048439&{CatalogState}";
    private const string EditorAddress = $"/editor/{RowId}?{EntryState}";
    private const string NextEditorAddress = $"/editor/{NextRowId}?{EntryState}";
    private const string EntryPageAddress = $"/catalog/Quest/1879048439?{CatalogState}";

    /// <summary>The names ASP.NET Core gives the typed clients, which are internal to the Frontend.</summary>
    private const string TranslationSystemClientName = "ITranslationSystemClient";
    private const string AuthSystemClientName = "IAuthSystemClient";

    private static readonly DateTimeOffset RowUpdatedAt = new(2026, 12, 30, 12, 30, 15, 123, TimeSpan.Zero);

    private readonly ProductionFrontendFactory _factory;

    private static CatalogTextSlotResponse CurrentSlot => Slot(GossipId, RowId);

    [Fact]
    public async Task Post_SaveAndNext_WithAChangedText_SavesThenReadsTheEntryAndOpensItsNextText()
    {
        // Arrange
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, typed: "Witaj.", saveAction: "next"));

        // Assert: the save's answer names the entry without a link, so the link comes from the row read before it.
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(posted).ShouldEndWith($"{NextEditorAddress}&previousSaved=true");
        translationSystem.Calls.ShouldBe([$"GET {RowAddress}", $"PUT {UpsertAddress}", $"GET {EntryAddress}"]);
    }

    [Theory]
    [InlineData("next", StoredText)]
    [InlineData("skip", StoredText)]
    [InlineData("skip", "Witaj.")]
    [InlineData("skip", "")]
    public async Task Post_WithNothingToSave_OpensTheNextTextOfTheEntryWithNoSaveAndNoLine(string saveAction, string typed)
    {
        // Arrange
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, typed, saveAction));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(posted).ShouldEndWith(NextEditorAddress);
        translationSystem.Saves.ShouldBeEmpty();
    }

    /// <summary>Only the link „Następny nieprzetłumaczony” passes over a text that has its Polish already.</summary>
    [Theory]
    [InlineData("next")]
    [InlineData("skip")]
    public async Task Post_WhenTheNextTextIsTranslatedAlready_OpensItAndPassesOverNothing(string saveAction)
    {
        // Arrange
        CatalogTextSlotResponse next = Slot(GossipId + 1, NextRowId);
        CatalogTextSlotResponse translatedNext = next with
        {
            Translation = next.Translation! with { Status = TranslationStatus.Draft }
        };
        CatalogTextSlotResponse untranslated = Slot(GossipId + 2, "3f2504e0-4f89-41d3-9a0c-0305e82c3304");
        StubTranslationSystem translationSystem = new() { Slots = [CurrentSlot, translatedNext, untranslated] };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, StoredText, saveAction));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(posted).ShouldEndWith(NextEditorAddress);
    }

    [Theory]
    [InlineData("next", "Witaj.", "saved")]
    [InlineData("next", StoredText, "unchanged")]
    [InlineData("skip", "Witaj.", "unchanged")]
    public async Task Post_OnTheLastText_GoesBackToTheEntryWithTheNoteOfThatPress(string saveAction, string typed, string note)
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { Slots = [CurrentSlot] };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, typed, saveAction));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(posted).ShouldEndWith($"{EntryPageAddress}&lastText={note}");
    }

    [Theory]
    [InlineData("next", "Witaj.", "&saved=true&nextFailed=true")]
    [InlineData("next", StoredText, "&nextFailed=true")]
    [InlineData("skip", "Witaj.", "&nextFailed=true")]
    public async Task Post_WhenTheEntryCannotBeRead_StaysOnTheTextWithTheLines(string saveAction, string typed, string flags)
    {
        // Arrange: the form posts to its own address, so an old flag comes along and must not come back.
        StubTranslationSystem translationSystem = new() { EntryLoads = false };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            SavePost(antiforgeryToken, typed, saveAction, $"{EditorAddress}&previousSaved=true"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(posted).ShouldEndWith($"{EditorAddress}{flags}");
    }

    [Theory]
    [InlineData("next", "Witaj.", "&saved=true&nextFailed=true")]
    [InlineData("next", StoredText, "&nextFailed=true")]
    [InlineData("skip", "Witaj.", "&nextFailed=true")]
    public async Task Post_WhenAnImportTookTheTextOutOfTheEntryAfterThePageWasDrawn_SaysSoAndNeverCallsItTheLastText(
        string saveAction,
        string typed,
        string flags)
    {
        // Arrange: the row still loads, but no entry names it any more.
        StubTranslationSystem translationSystem = new() { Memberships = [] };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, typed, saveAction));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(posted).ShouldEndWith($"{EditorAddress}{flags}");
    }

    [Theory]
    [InlineData("next", "Witaj.", "&saved=true&nextFailed=true")]
    [InlineData("skip", "Witaj.", "&nextFailed=true")]
    public async Task Post_WhenTheFreshEntryNoLongerHasTheText_NeverCallsItTheLastText(string saveAction, string typed, string flags)
    {
        // Arrange: the import landed between the read of the row and the read of the entry.
        StubTranslationSystem translationSystem = new() { Slots = [Slot(GossipId - 1, NextRowId)] };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, typed, saveAction));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(posted).ShouldEndWith($"{EditorAddress}{flags}");
    }

    [Theory]
    [InlineData("next", "Witaj.", "&previousSaved=true")]
    [InlineData("next", StoredText, "")]
    [InlineData("skip", "Witaj.", "")]
    public async Task Post_WhenAnImportLeftTheOpenTextNothingToTranslateBetweenTheReads_StillOpensTheTextAfterIt(
        string saveAction,
        string typed,
        string flags)
    {
        // Arrange: the row still offered a save when it was read, and its slot of the entry does not.
        StubTranslationSystem translationSystem = new()
        {
            Slots =
            [
                CurrentSlot with
                {
                    Translation = CurrentSlot.Translation! with { Status = TranslationStatus.NothingToTranslate, Links = [] }
                },
                Slot(GossipId + 1, NextRowId)
            ]
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, typed, saveAction));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(posted).ShouldEndWith($"{NextEditorAddress}{flags}");
    }

    [Theory]
    [InlineData("next")]
    [InlineData("skip")]
    public async Task Post_WhenAnImportLeftTheOpenTextNothingToTranslate_StillOpensTheTextAfterIt(string saveAction)
    {
        // Arrange: the row and its slot offer no save any more, and the entry's page folds the text at its end.
        StubTranslationSystem translationSystem = new()
        {
            RowTakesASave = false,
            Slots =
            [
                CurrentSlot with
                {
                    Translation = CurrentSlot.Translation! with { Status = TranslationStatus.NothingToTranslate, Links = [] }
                },
                Slot(GossipId + 1, NextRowId)
            ]
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, StoredText, saveAction));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(posted).ShouldEndWith(NextEditorAddress);
    }

    [Theory]
    [InlineData("skip", "Witaj.")]
    [InlineData("next", StoredText)]
    public async Task Post_WhenTheRowDoesNotLoad_SaysThatTheNextTextDidNotOpen(string saveAction, string typed)
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { RowLoads = false };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, typed, saveAction));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(posted).ShouldEndWith($"{EditorAddress}&nextFailed=true");
        translationSystem.Calls.ShouldBe([$"GET {RowAddress}"]);
    }

    /// <summary>The save drops line breaks at the end, but with no English to check against, they count as a change.</summary>
    [Theory]
    [InlineData("Witaj.")]
    [InlineData(StoredText + "\r\n")]
    public async Task Post_SaveAndNext_WhenTheRowDoesNotLoad_KeepsAChangedTextInTheRecoveryForm(string typed)
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { RowLoads = false };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, typed, saveAction: "next"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        RecoveryTextarea().Match(page).Groups["text"].Value.ShouldBe(typed);
        page.ShouldContain($"href=\"{EntryPageAddress}\">← Wróć do zadania</a>");
        translationSystem.Saves.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("save-translation", "DraftField", "Witaj.", "&saved=true")]
    [InlineData("save-translation", "SaveAction", "fill", "&filled=0")]
    [InlineData("approve-translation", "ProposalIdField", LiveProposalId, "&approved=true")]
    [InlineData("restore-translation", "RestoreProposalIdField", LiveProposalId, "&restored=true")]
    public async Task Post_ThatStaysOnTheText_ComesBackWithTheEntryAndTheCatalogList(
        string form,
        string field,
        string value,
        string flag)
    {
        // Arrange: the text is live already, so an approve and a restore of it are done with no call.
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        Dictionary<string, string> fields = new()
        {
            ["_handler"] = form,
            ["__RequestVerificationToken"] = await browser.ReadAntiforgeryTokenAsync("/terms"),
            ["DraftField"] = StoredText,
            ["UpdatedAtField"] = RowUpdatedAt.ToString("O", CultureInfo.InvariantCulture),
            ["RestoreUpdatedAtField"] = RowUpdatedAt.ToString("O", CultureInfo.InvariantCulture)
        };
        fields[field] = value;
        using HttpRequestMessage post = new(HttpMethod.Post, $"{EditorAddress}&previousSaved=true&historyPage=2")
        {
            Content = new FormUrlEncodedContent(fields)
        };

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(post);

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(posted).ShouldEndWith($"{EditorAddress}{flag}");
    }

    [Fact]
    public async Task Post_WhenTheSaveIsRefused_KeepsTheTypedTextAndDrawsTheStepsOfTheEntryAfterTheWrite()
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { SaveAnswer = HttpStatusCode.Conflict };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, typed: "Witaj.", saveAction: "next"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        TranslatedTextarea().Match(page).Groups["text"].Value.ShouldBe("Witaj.");
        page.ShouldContain($"href=\"{NextEditorAddress}\">Następny tekst →</a>");
        translationSystem.Calls.Count(call => call == $"GET {EntryAddress}").ShouldBe(1);
        translationSystem.Calls.TakeWhile(call => call != $"PUT {UpsertAddress}").ShouldBe([$"GET {RowAddress}"]);
    }

    [Fact]
    public async Task Post_SaveAndNext_WithSlips_StopsAndItsMimoToOpensTheNextTextOfTheEntry()
    {
        // Arrange: no full stop at the end, which the English has.
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage stopped = await browser.SendAsync(SavePost(antiforgeryToken, typed: "Witaj", saveAction: "next"));
        int savesAtTheStop = translationSystem.Saves.Count;
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, typed: "Witaj", saveAction: "next-anyway"));

        // Assert
        stopped.StatusCode.ShouldBe(HttpStatusCode.OK);
        string stopPage = WebUtility.HtmlDecode(await stopped.Content.ReadAsStringAsync());
        NextAnywayButton().IsMatch(stopPage).ShouldBeTrue();
        stopPage.ShouldContain($"href=\"{NextEditorAddress}\">Następny tekst →</a>");
        savesAtTheStop.ShouldBe(0);
        translationSystem.Saves.ShouldBe(["Witaj"]);
        LocationOf(posted).ShouldEndWith($"{NextEditorAddress}&previousSaved=true");
    }

    /// <summary>An entry nobody can read leaves the address to the translation list, whose place decides then.</summary>
    [Fact]
    public async Task Post_Next_WithAnEntryItCannotReadAndAPlace_GoesOnInTheTranslationList()
    {
        // Arrange
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            SavePost(antiforgeryToken, StoredText, saveAction: "skip", $"/editor/{RowId}?entry=..%2F5&page=2&place=azoxOjI"));

        // Assert
        LocationOf(posted).ShouldEndWith("/translations?page=2&lastRow=unchanged");
        translationSystem.Calls.ShouldBe([$"GET {RowAddress}", $"GET {CollectionAddress}"]);
    }

    public EditorCatalogEntryPostTests(ProductionFrontendFactory factory)
    {
        _factory = factory;
    }

    /// <summary>The page writes one line break before the text, which the browser drops (spec 0018).</summary>
    [GeneratedRegex("""<textarea id="translated"[^>]*>\n(?<text>[^<]*)</textarea>""")]
    private static partial Regex TranslatedTextarea();

    [GeneratedRegex("""<textarea id="translated-recovery"[^>]*>(?<text>[^<]*)</textarea>""")]
    private static partial Regex RecoveryTextarea();

    [GeneratedRegex("""<button(?=[^>]*\bname="SaveAction")(?=[^>]*\bvalue="next-anyway")[^>]*>Zapisz mimo to</button>""")]
    private static partial Regex NextAnywayButton();

    private static string LocationOf(HttpResponseMessage response) =>
        response.Headers.Location.ShouldNotBeNull().OriginalString;

    private WebApplicationFactory<Program> CreateHost(StubTranslationSystem translationSystem) =>
        _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.Configure<OpenIdConnectOptions>(
                OpenIdConnectDefaults.AuthenticationScheme,
                options => options.BackchannelHttpHandler = new UnreachableServer());
            services.AddHttpClient(TranslationSystemClientName)
                .ConfigurePrimaryHttpMessageHandler(() => translationSystem);
            services.AddHttpClient(AuthSystemClientName)
                .ConfigurePrimaryHttpMessageHandler(() => new StubAuthSystem());
        }));

    private static HttpRequestMessage SavePost(
        string antiforgeryToken,
        string typed,
        string saveAction,
        string address = EditorAddress) =>
        new(HttpMethod.Post, address)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["_handler"] = "save-translation",
                ["__RequestVerificationToken"] = antiforgeryToken,
                ["DraftField"] = typed,
                ["ShownTextField"] = StoredText,
                ["SaveAction"] = saveAction
            })
        };

    private static CatalogEntryMembershipResponse Membership(bool withLink) =>
        new(Did, "Quest", "The Bird and Baby", "ObjectiveDialog", ObjectiveIndex: 1)
        {
            Links = withLink ? [new LinkDto(EntryAddress, Rels.CatalogEntry, "GET")] : []
        };

    private static CatalogTextSlotResponse Slot(long gossipId, string rowId) =>
        new((int)gossipId, "ObjectiveDialog", ObjectiveIndex: 1, FileId, gossipId, new TranslationListItemResponse(
            TranslationId.Create(Guid.Parse(rowId)),
            FileId,
            gossipId,
            SourceText,
            null,
            TranslationStatus.Untranslated,
            null,
            DateTimeOffset.UnixEpoch)
        {
            Links = [new LinkDto($"{CollectionAddress}/{rowId}/translated-text", Rels.Upsert, "PUT")]
        });

    /// <summary>
    /// One approved row of a quest with a text after it. It remembers every call but the service document's, in order.
    /// </summary>
    private sealed class StubTranslationSystem : HttpMessageHandler
    {
        private readonly ConcurrentQueue<string> _calls = new();
        private readonly ConcurrentQueue<string> _saves = new();

        public bool RowLoads { get; init; } = true;

        /// <summary>False leaves the save link out, as on a row that became read-only.</summary>
        public bool RowTakesASave { get; init; } = true;

        public bool EntryLoads { get; init; } = true;

        public HttpStatusCode SaveAnswer { get; init; } = HttpStatusCode.OK;

        /// <summary>The places the row names when it is read on its own.</summary>
        public IReadOnlyList<CatalogEntryMembershipResponse> Memberships { get; init; } = [Membership(withLink: true)];

        public IReadOnlyList<CatalogTextSlotResponse> Slots { get; init; } = [CurrentSlot, Slot(GossipId + 1, NextRowId)];

        public IReadOnlyList<string> Calls => [.. _calls];

        /// <summary>The text of every save.</summary>
        public IReadOnlyList<string> Saves => [.. _saves];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string address = request.RequestUri.ShouldNotBeNull().GetLeftPart(UriPartial.Path);
            if (address == $"{TmsOrigin}/")
            {
                return StubAnswers.HateoasJson(ServiceDocument());
            }

            string call = $"{request.Method.Method} {address}";
            _calls.Enqueue(call);

            return call switch
            {
                $"GET {RowAddress}" when RowLoads => StubAnswers.HateoasJson(Row(StoredText) with { Memberships = Memberships }),
                $"GET {EntryAddress}" when EntryLoads => StubAnswers.HateoasJson(Entry()),
                $"GET {PanelAddress}" => StubAnswers.HateoasJson(
                    new SameSourceTextTranslationsResponse([], TotalCount: 0, HasConflictingTranslations: false)),
                $"GET {CollectionAddress}" => StubAnswers.HateoasJson(new PaginationResponse<TranslationListItemResponse>
                {
                    Items = [], Page = 2, PageSize = 50, TotalCount = 60
                }),
                $"PUT {UpsertAddress}" => await SaveAsync(request, cancellationToken),

                // Not a 503, which the website asks for again.
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
        }

        private static DiscoveryResponse ServiceDocument() =>
            new("tms")
            {
                Links =
                [
                    new LinkDto(CollectionAddress, Rels.Translations, "GET"),

                    // The signed-in marker: without it the website takes the session for dead after this answer.
                    new LinkDto($"{TmsOrigin}/advertised/contributions", Rels.ContributionDataExport, "GET")
                ]
            };

        /// <summary>The answer of a save names the places without their links, as the API's does.</summary>
        private async Task<HttpResponseMessage> SaveAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            SaveTranslatedTextRequest save = await request.Content.ShouldNotBeNull()
                .ReadFromJsonAsync<SaveTranslatedTextRequest>(cancellationToken)
                ?? throw new InvalidOperationException("A save with no body.");
            _saves.Enqueue(save.TranslatedText);

            return SaveAnswer == HttpStatusCode.OK
                ? StubAnswers.HateoasJson(Row(save.TranslatedText) with { Memberships = [Membership(withLink: false)] })
                : new HttpResponseMessage(SaveAnswer);
        }

        private CatalogEntryDetailResponse Entry() =>
            new(Did, "Quest", "The Bird and Baby", "Shire", 7, new CatalogEntryProgressResponse(Slots.Count, 0, 0, 0, Slots.Count, 0), Slots);

        private TranslationDetailResponse Row(string text) =>
            new(
                TranslationId.Create(Guid.Parse(RowId)),
                FileId,
                GossipId,
                SourceText,
                ArgsOrder: null,
                ArgsId: null,
                text,
                PreviousSourceText: null,
                Submitter: null,
                Approver: null,
                TranslationStatus.Approved,
                CreatedAt: DateTimeOffset.UnixEpoch,
                UpdatedAt: RowUpdatedAt)
            {
                Links =
                [
                    new LinkDto(PanelAddress, Rels.SameSourceText, "GET"),
                    .. RowTakesASave ? [new LinkDto(UpsertAddress, Rels.Upsert, "PUT")] : Array.Empty<LinkDto>()
                ],
                LiveProposal = new TranslationProposalResponse(
                    TranslationProposalId.Create(Guid.Parse(LiveProposalId)),
                    text,
                    new TranslatorSummaryResponse(TranslatorId.Create(), "Frodo"),
                    TranslationProposalOrigin.Save,
                    CopiedFromProposalId: null,
                    TranslationProposalOutcome.Approved,
                    RowUpdatedAt,
                    DecidedBy: null,
                    DecidedAt: null)
            };
    }

    /// <summary>The auth API's service document, with no account links; nothing on this page needs more.</summary>
    private sealed class StubAuthSystem : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(request.RequestUri?.GetLeftPart(UriPartial.Path) == $"{AuthOrigin}/"
                ? StubAnswers.HateoasJson(new AuthDiscoveryResponse("auth"))
                : new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}
