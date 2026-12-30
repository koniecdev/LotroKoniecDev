using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Contracts.Discovery;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using AuthDiscoveryResponse = LotroKoniecDev.AuthSystem.Contracts.Discovery.DiscoveryResponse;

namespace LotroKoniecDev.Frontend.Tests.Integration.Shared;

/// <summary>
/// A stand-in translation API with one catalog entry. A test changes its texts between two requests to play another
/// person, and it remembers every approve it got.
/// </summary>
public sealed class OneCatalogEntryTranslationSystem : HttpMessageHandler
{
    public const string PagePath = "/catalog/Quest/1879048439";

    private const string TmsOrigin = "https://tms.staging.invalid";
    private const string AuthOrigin = "https://auth.staging.invalid";
    private const string EntriesAddress = $"{TmsOrigin}/advertised/catalog-entries";
    private const string ApproveAddress = $"{TmsOrigin}/advertised/approve";
    private const int FileId = 620756992;

    /// <summary>The names ASP.NET Core gives the typed clients, which are internal to the Frontend.</summary>
    private const string TranslationSystemClientName = "ITranslationSystemClient";
    private const string AuthSystemClientName = "IAuthSystemClient";

    private readonly ConcurrentQueue<BulkApproveTranslationsRequest> _approves = new();
    private readonly ConcurrentQueue<string> _reads = new();

    /// <summary>The rows the entry shows now.</summary>
    public IReadOnlyList<TranslationListItemResponse> Rows { get; set; } = [];

    /// <summary>False plays an account that lost its admin role.</summary>
    public bool OffersTheApprove { get; set; } = true;

    /// <summary>Another answer than the entry, for example a 404 after an import dropped it.</summary>
    public HttpStatusCode? EntryRefusal { get; set; }

    /// <summary>The answer to an approve. By default every row of the request is approved.</summary>
    public Func<BulkApproveTranslationsRequest, HttpResponseMessage> ApproveAnswer { get; set; } =
        request => Approved(request.Items.Count, skipped: 0);

    public IReadOnlyList<BulkApproveTranslationsRequest> Approves => [.. _approves];

    /// <summary>The addresses the website asked for, without the service document's.</summary>
    public IReadOnlyList<string> Reads => [.. _reads];

    public static HttpResponseMessage Approved(int approved, int skipped) =>
        StubAnswers.HateoasJson(new BulkApproveTranslationsResponse(approved + skipped, approved, skipped));

    public static HttpResponseMessage Refused(HttpStatusCode status, string errorCode) =>
        new(status)
        {
            Content = JsonContent.Create(
                new ProblemDetails { Status = (int)status, Title = "English title", Extensions = { ["errorCode"] = errorCode } },
                mediaType: new MediaTypeHeaderValue("application/problem+json"))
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

        if (request.Method == HttpMethod.Post && address == ApproveAddress)
        {
            BulkApproveTranslationsRequest approve =
                await request.Content!.ReadFromJsonAsync<BulkApproveTranslationsRequest>(cancellationToken)
                ?? throw new InvalidOperationException("An approve with an empty body.");
            _approves.Enqueue(approve);
            return ApproveAnswer(approve);
        }

        _reads.Enqueue(address);
        if (address != $"{EntriesAddress}/Quest/1879048439")
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        return EntryRefusal switch
        {
            null => StubAnswers.HateoasJson(Entry()),
            HttpStatusCode.NotFound => Refused(HttpStatusCode.NotFound, "CatalogEntry.NotFound"),
            { } refusal => new HttpResponseMessage(refusal)
        };
    }

    private static DiscoveryResponse ServiceDocument() =>
        new("tms")
        {
            Links =
            [
                new LinkDto(EntriesAddress, Rels.CatalogEntries, "GET"),

                // The signed-in marker: without it the website takes the session for dead after this answer.
                new LinkDto($"{TmsOrigin}/advertised/contributions", Rels.ContributionDataExport, "GET")
            ]
        };

    private CatalogEntryDetailResponse Entry() =>
        new(
            1879048439, "Quest", "The Bird and Baby", "Shire", 7,
            new CatalogEntryProgressResponse(Rows.Count, 0, Rows.Count, 0, 0, 0),
            [.. Rows.Select((row, index) => new CatalogTextSlotResponse(index, "ObjectiveDialog", 1, FileId, index + 1, row))])
        {
            Links = OffersTheApprove ? [new LinkDto(ApproveAddress, Rels.BulkApprove, "POST")] : []
        };

    /// <summary>The auth API's service document, with no account links; the page needs nothing more.</summary>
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
