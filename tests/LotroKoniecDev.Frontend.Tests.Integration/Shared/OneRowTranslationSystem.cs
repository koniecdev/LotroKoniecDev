using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Discovery;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using AuthDiscoveryResponse = LotroKoniecDev.AuthSystem.Contracts.Discovery.DiscoveryResponse;

namespace LotroKoniecDev.Frontend.Tests.Integration.Shared;

/// <summary>
/// A stand-in translation API with one row that keeps the API's rule about the text a save replaces (#1589):
/// no tag is a 428, the tag of another text a 412, and the text the row already shows changes nothing. It
/// remembers what each save and fill sent.
/// </summary>
public sealed class OneRowTranslationSystem : HttpMessageHandler
{
    public const string RowId = "3f2504e0-4f89-41d3-9a0c-0305e82c3302";
    public const string AboveId = "0192a000-0000-7000-8000-0000000000aa";
    public const string NextRowId = "3f2504e0-4f89-41d3-9a0c-0305e82c3303";
    public const string NextPlace = "azo2MjA3NTY5OTI6MTAwNA";
    public const int FileId = 620756992;
    public const long GossipId = 1003;
    public const string SourceText = "Hello.";

    private const string TmsOrigin = "https://tms.staging.invalid";
    private const string AuthOrigin = "https://auth.staging.invalid";
    private const string ListAddress = $"{TmsOrigin}/advertised/translations";
    private const string RowAddress = $"{ListAddress}/{RowId}";

    /// <summary>The names ASP.NET Core gives the typed clients, which are internal to the Frontend.</summary>
    private const string TranslationSystemClientName = "ITranslationSystemClient";
    private const string AuthSystemClientName = "IAuthSystemClient";

    private readonly ConcurrentQueue<SentText> _saves = new();
    private readonly ConcurrentQueue<SentText> _fills = new();
    private int _rowReads;
    private bool _writeReceived;

    /// <summary>The Polish the row shows now. A test changes it to play another person's save.</summary>
    public string? ShownText { get; set; }

    /// <summary>With it, <see cref="ShownText"/> is a proposal that waits over this live text (spec 0014).</summary>
    public string? LiveText { get; init; }

    /// <summary>Another person's save that lands after the website read the row and before its save arrives.</summary>
    public string? SavedByAnotherPersonBeforeTheWrite { get; set; }

    /// <summary>Another refusal than the tag's, with its error code.</summary>
    public (HttpStatusCode Status, string Code)? Refusal { get; init; }

    public bool RowLoads { get; init; } = true;

    public bool RowLoadsAfterAWrite { get; init; } = true;

    /// <summary>False plays an import that removes the row right after a write, so it offers no save any more.</summary>
    public bool RowOffersItsSaveAfterAWrite { get; init; } = true;

    public bool ListLoads { get; init; } = true;

    public bool ListHasTheRow { get; init; } = true;

    /// <summary>How many empty rows with the same English the panel offers to fill. Null: no panel.</summary>
    public int? EmptyRows { get; init; }

    /// <summary>Every answer waits for it, so a test sees the page while its data still loads.</summary>
    public Task HeldUntil { get; init; } = Task.CompletedTask;

    public IReadOnlyList<SentText> Saves => [.. _saves];

    public IReadOnlyList<SentText> Fills => [.. _fills];

    public int RowReads => _rowReads;

    /// <summary>A tag in the API's own shape, different for every text these tests use.</summary>
    public static string TagOf(string? text) =>
        text is null ? "\"none\"" : $"\"{Convert.ToHexStringLower(Encoding.UTF8.GetBytes(text))}\"";

    public WebApplicationFactory<Program> CreateHost(ProductionFrontendFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);

        return factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.Configure<OpenIdConnectOptions>(
                OpenIdConnectDefaults.AuthenticationScheme,
                options => options.BackchannelHttpHandler = new UnreachableServer());
            services.AddHttpClient(TranslationSystemClientName)
                .ConfigurePrimaryHttpMessageHandler(() => this);
            services.AddHttpClient(AuthSystemClientName)
                .ConfigurePrimaryHttpMessageHandler(() => new StubAuthSystem());
        }));
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        Uri uri = request.RequestUri ?? throw new InvalidOperationException("A call with no address.");

        // As a real call does, so a streamed page's answer has started before the save ends.
        await Task.Yield();
        await HeldUntil.WaitAsync(cancellationToken);

        return $"{request.Method.Method} {uri.GetLeftPart(UriPartial.Path)}" switch
        {
            $"GET {TmsOrigin}/" => StubAnswers.HateoasJson(ServiceDocument()),
            $"GET {ListAddress}" => ListAnswer(uri),
            $"GET {RowAddress}" => RowAnswer(),
            $"GET {RowAddress}/same-source-text" => StubAnswers.HateoasJson(Panel()),
            $"PUT {RowAddress}/translated-text" => await SaveAsync(request, cancellationToken),
            $"POST {RowAddress}/fill-identical" => await FillAsync(request, cancellationToken),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        };
    }

    private static DiscoveryResponse ServiceDocument() =>
        new("tms")
        {
            Links =
            [
                new LinkDto(ListAddress, Rels.Translations, "GET"),

                // The signed-in marker: without it the website takes the session for dead after this answer.
                new LinkDto($"{TmsOrigin}/advertised/contributions", Rels.ContributionDataExport, "GET")
            ]
        };

    private HttpResponseMessage RowAnswer()
    {
        Interlocked.Increment(ref _rowReads);
        return RowLoads && (RowLoadsAfterAWrite || !_writeReceived)
            ? StubAnswers.HateoasJson(Row())
            : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
    }

    /// <summary>The list, or with <c>after</c> the read "Zapisz i następny" makes.</summary>
    private HttpResponseMessage ListAnswer(Uri uri)
    {
        if (QueryHelpers.ParseQuery(uri.Query).ContainsKey(nameof(ListTranslationsRequest.After)))
        {
            return StubAnswers.HateoasJson(Page([ListRow(NextRowId, GossipId + 1, null) with { Place = NextPlace }]));
        }

        List<TranslationListItemResponse> rows = [ListRow(AboveId, GossipId - 1, "Wiersz powyżej.")];
        if (ListHasTheRow)
        {
            rows.Add(ListRow(RowId, GossipId, ShownText));
        }

        return ListLoads ? StubAnswers.HateoasJson(Page(rows)) : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
    }

    private async Task<HttpResponseMessage> SaveAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        SaveTranslatedTextRequest save = await ReadBodyAsync<SaveTranslatedTextRequest>(request, cancellationToken);
        SentText sent = new(save.TranslatedText, IfMatchOf(request));
        _saves.Enqueue(sent);

        return Write(sent) ?? StubAnswers.HateoasJson(Row());
    }

    private async Task<HttpResponseMessage> FillAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        FillIdenticalTranslationsRequest fill =
            await ReadBodyAsync<FillIdenticalTranslationsRequest>(request, cancellationToken);
        SentText sent = new(fill.TranslatedText, IfMatchOf(request));
        _fills.Enqueue(sent);
        bool changes = fill.TranslatedText != ShownText;

        return Write(sent)
               ?? StubAnswers.HateoasJson(new FillIdenticalTranslationsResponse(Row(), EmptyRows ?? 0, changes));
    }

    private static async Task<T> ReadBodyAsync<T>(HttpRequestMessage request, CancellationToken cancellationToken)
        where T : class
    {
        HttpContent content = request.Content ?? throw new InvalidOperationException("A write with no body.");
        return await content.ReadFromJsonAsync<T>(cancellationToken)
            ?? throw new InvalidOperationException("A write with an empty body.");
    }

    /// <returns>The refusal, or <c>null</c> when the row shows the sent text now.</returns>
    private HttpResponseMessage? Write(SentText sent)
    {
        ShownText = SavedByAnotherPersonBeforeTheWrite ?? ShownText;
        SavedByAnotherPersonBeforeTheWrite = null;
        _writeReceived = true;

        if (Refusal is { } refusal)
        {
            return Problem(refusal.Status, refusal.Code);
        }

        if (sent.IfMatch is null)
        {
            return Problem(HttpStatusCode.PreconditionRequired, "Translations.TextTagRequired");
        }

        if (sent.Text != ShownText && sent.IfMatch != TagOf(ShownText))
        {
            return Problem(HttpStatusCode.PreconditionFailed, "Translations.StaleText");
        }

        ShownText = sent.Text;
        return null;
    }

    private static string? IfMatchOf(HttpRequestMessage request) =>
        request.Headers.TryGetValues("If-Match", out IEnumerable<string>? values) ? string.Join(", ", values) : null;

    private static HttpResponseMessage Problem(HttpStatusCode status, string code) =>
        new(status)
        {
            Content = JsonContent.Create(
                new ProblemDetails { Status = (int)status, Title = "English title", Extensions = { ["errorCode"] = code } },
                mediaType: new MediaTypeHeaderValue("application/problem+json"))
        };

    private static PaginationResponse<TranslationListItemResponse> Page(IReadOnlyCollection<TranslationListItemResponse> rows) =>
        new() { Items = rows, Page = 1, PageSize = 25, TotalCount = rows.Count };

    private static TranslationListItemResponse ListRow(string id, long gossipId, string? shownText) =>
        new(
            TranslationId.Create(Guid.Parse(id)),
            FileId,
            gossipId,
            SourceText,
            shownText,
            shownText is null ? TranslationStatus.Untranslated : TranslationStatus.Draft,
            Submitter: null,
            UpdatedAt: DateTimeOffset.UnixEpoch)
        {
            TranslatedTextETag = TagOf(shownText),
            Links = [new LinkDto($"{ListAddress}/{id}/translated-text", Rels.Upsert, "PUT")]
        };

    private TranslationDetailResponse Row()
    {
        List<LinkDto> links = [];
        if (RowOffersItsSaveAfterAWrite || !_writeReceived)
        {
            links.Add(new LinkDto($"{RowAddress}/translated-text", Rels.Upsert, "PUT"));
        }

        if (EmptyRows is not null)
        {
            links.Add(new LinkDto($"{RowAddress}/same-source-text", Rels.SameSourceText, "GET"));
        }

        return new TranslationDetailResponse(
            TranslationId.Create(Guid.Parse(RowId)),
            FileId,
            GossipId,
            SourceText,
            ArgsOrder: null,
            ArgsId: null,
            LiveText ?? ShownText,
            PreviousSourceText: null,
            Submitter: null,
            Approver: null,
            ShownText is null ? TranslationStatus.Untranslated : TranslationStatus.Draft,
            CreatedAt: DateTimeOffset.UnixEpoch,
            UpdatedAt: DateTimeOffset.UnixEpoch)
        {
            WaitingProposal = LiveText is null || ShownText is null ? null : WaitingProposal(ShownText),
            TranslatedTextETag = TagOf(ShownText),
            Links = links
        };
    }

    private static TranslationProposalResponse WaitingProposal(string text) =>
        new(
            TranslationProposalId.Create(),
            text,
            new TranslatorSummaryResponse(TranslatorId.Create(), "Frodo"),
            TranslationProposalOrigin.Save,
            CopiedFromProposalId: null,
            TranslationProposalOutcome.Waiting,
            DateTimeOffset.UnixEpoch,
            DecidedBy: null,
            DecidedAt: null);

    private SameSourceTextTranslationsResponse Panel()
    {
        SameSourceTextItemResponse twin = new(
            TranslationId.Create(Guid.Parse(AboveId)), FileId, GossipId - 1, null, TranslationStatus.Untranslated, null);

        return new SameSourceTextTranslationsResponse([twin], TotalCount: 1, HasConflictingTranslations: false, EmptyRows ?? 0)
        {
            Links = EmptyRows > 0 ? [new LinkDto($"{RowAddress}/fill-identical", Rels.FillIdentical, "POST")] : []
        };
    }

    /// <summary>The auth API's service document, with no account links; nothing on these pages needs more.</summary>
    private sealed class StubAuthSystem : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(request.RequestUri?.GetLeftPart(UriPartial.Path) == $"{AuthOrigin}/"
                ? StubAnswers.HateoasJson(new AuthDiscoveryResponse("auth"))
                : new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    /// <summary>What a save or a fill sent: its text and its <c>If-Match</c>, <c>null</c> when it had none.</summary>
    public sealed record SentText(string Text, string? IfMatch);
}
