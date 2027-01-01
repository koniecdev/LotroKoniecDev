using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using LotroKoniecDev.Hateoas.Abstractions;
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

namespace LotroKoniecDev.Frontend.Tests.Integration.Shared;

/// <summary>
/// A stand-in translation API for the two send-backs (#1345): a list for the page of many texts, one row for the
/// editor. It remembers every send-back it got.
/// </summary>
public sealed class SendBackTranslationSystem : HttpMessageHandler
{
    public const int FileId = 620756992;

    /// <summary>The Polish words of a 503 (ApiProblemCopy).</summary>
    public const string ServiceUnavailableMessage = "Usługa jest chwilowo niedostępna. Spróbuj ponownie za chwilę.";

    private const string TmsOrigin = "https://tms.staging.invalid";
    private const string AuthOrigin = "https://auth.staging.invalid";
    private const string ListAddress = $"{TmsOrigin}/advertised/translations";
    private const string BulkRejectAddress = $"{TmsOrigin}/advertised/bulk-reject";
    private const string RejectAddress = $"{TmsOrigin}/advertised/reject";
    private const string ApproveAddress = $"{TmsOrigin}/advertised/approve";

    /// <summary>The names ASP.NET Core gives the typed clients, which are internal to the Frontend.</summary>
    private const string TranslationSystemClientName = "ITranslationSystemClient";
    private const string AuthSystemClientName = "IAuthSystemClient";

    private static readonly TranslatorSummaryResponse Author = new(TranslatorId.Create(), "Bilbo");

    private readonly ConcurrentQueue<BulkRejectTranslationProposalsRequest> _bulkRejects = new();
    private readonly ConcurrentQueue<RejectTranslationProposalRequest> _rejects = new();

    /// <summary>The rows of the list, on one page.</summary>
    public IReadOnlyList<TranslationListItemResponse> Rows { get; init; } = [];

    public int TotalPages { get; init; } = 1;

    /// <summary>False plays an account that lost its role after the page was opened.</summary>
    public bool OffersTheBulkReject { get; init; } = true;

    public bool ListLoads { get; init; } = true;

    public Func<BulkRejectTranslationProposalsRequest, HttpResponseMessage> BulkAnswer { get; init; } =
        request => StubAnswers.HateoasJson(new BulkRejectTranslationProposalsResponse(request.Items.Count, request.Items.Count, 0, 0));

    /// <summary>The editor's row. Null: it cannot be read.</summary>
    public TranslationDetailResponse? Detail { get; set; }

    public HttpResponseMessage? RejectRefusal { get; init; }

    /// <summary>Another person's write that lands between the website's read of the row and its send-back.</summary>
    public TranslationDetailResponse? DetailAfterTheReject { get; init; }

    /// <summary>The answer to an approve, with the code of a text whose marker count does not fit.</summary>
    public bool RefusesTheApproveForItsMarkers { get; init; }

    public static LinkDto RejectLink { get; } = new(RejectAddress, Rels.Reject, "POST");

    public static LinkDto ApproveLink { get; } = new(ApproveAddress, Rels.Approve, "POST");

    public IReadOnlyList<BulkRejectTranslationProposalsRequest> BulkRejects => [.. _bulkRejects];

    public IReadOnlyList<RejectTranslationProposalRequest> Rejects => [.. _rejects];

    /// <summary>A row whose text somebody else wrote and that waits, so this account may send it back.</summary>
    public static TranslationListItemResponse Waiting(long gossipId, string polish) =>
        Row(gossipId, polish, TranslationStatus.Draft) with
        {
            ProposalToApprove = new TranslationProposalSummaryResponse(
                TranslationProposalId.Create(), polish, Author, TranslationProposalOutcome.Waiting)
            {
                Links = [new LinkDto(RejectAddress, Rels.Reject, "POST")]
            }
        };

    /// <summary>A row with no text this account may send back.</summary>
    public static TranslationListItemResponse Row(long gossipId, string? polish, TranslationStatus status) =>
        new(
            TranslationId.Create(), FileId, gossipId, $"English {gossipId}", polish, status,
            polish is null ? null : Author,
            new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero))
        {
            TranslatedTextETag = "\"abc\""
        };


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
        string address = uri.GetLeftPart(UriPartial.Path);

        if (address == $"{TmsOrigin}/")
        {
            return StubAnswers.HateoasJson(ServiceDocument());
        }

        if (address == BulkRejectAddress)
        {
            BulkRejectTranslationProposalsRequest bulkReject =
                await BodyOfAsync<BulkRejectTranslationProposalsRequest>(request, cancellationToken);
            _bulkRejects.Enqueue(bulkReject);
            return BulkAnswer(bulkReject);
        }

        if (address == RejectAddress)
        {
            _rejects.Enqueue(await BodyOfAsync<RejectTranslationProposalRequest>(request, cancellationToken));
            Detail = DetailAfterTheReject ?? Detail;
            return RejectRefusal ?? new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        if (address == ApproveAddress && RefusesTheApproveForItsMarkers)
        {
            return OneCatalogEntryTranslationSystem.Refused(
                HttpStatusCode.BadRequest, "TranslationEntity.TranslatedText.PlaceholderCountMismatch");
        }

        if (address == ListAddress)
        {
            return ListLoads ? StubAnswers.HateoasJson(List()) : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        }

        if (Detail is null)
        {
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        }

        return address == $"{ListAddress}/{Detail.Id.Value}"
            ? StubAnswers.HateoasJson(Detail)
            : new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    /// <summary>As text, because the website sends a failed write again and a stream is read once.</summary>
    private static async Task<T> BodyOfAsync<T>(HttpRequestMessage request, CancellationToken cancellationToken) =>
        JsonSerializer.Deserialize<T>(await request.Content!.ReadAsStringAsync(cancellationToken), JsonSerializerOptions.Web)
        ?? throw new InvalidOperationException("A send-back with an empty body.");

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

    private PaginationResponse<TranslationListItemResponse> List() =>
        new()
        {
            Items = Rows,
            Page = 1,
            PageSize = 50,
            TotalCount = TotalPages > 1 ? TotalPages * 50 : Rows.Count,
            Links =
            [
                .. OffersTheBulkReject ? new[] { new LinkDto(BulkRejectAddress, Rels.BulkReject, "POST") } : [],
                .. TotalPages > 1 ? new[] { new LinkDto($"{ListAddress}?page=2", Rels.NextPage, "GET") } : []
            ]
        };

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
