using System.Net;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Contracts.Discovery;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;

namespace LotroKoniecDev.Frontend.Tests.Integration.Shared;

/// <summary>
/// A refused token gets the anonymous links from the open service document, never a 401, and a 401 from the
/// statistics.
/// </summary>
public sealed class DashboardTranslationSystem : HttpMessageHandler
{
    /// <summary>The name ASP.NET Core gives the typed client, which is internal to the Frontend.</summary>
    public const string ClientName = "ITranslationSystemClient";

    private const string TmsOrigin = "https://tms.staging.invalid";
    private const string StatsHref = $"{TmsOrigin}/advertised/translation-stats";
    private const string CatalogHref = $"{TmsOrigin}/advertised/catalog-categories";

    private int _unauthorized;

    public bool AcceptsTheToken { get; set; } = true;

    /// <summary>
    /// The answer with the numbers of the catalog, made once per call. Null, as by default, offers no such link.
    /// </summary>
    public Func<Task<HttpResponseMessage>>? CatalogAnswer { get; init; }

    /// <summary>So a test can tell which path marked the session.</summary>
    public int Unauthorized => _unauthorized;

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        Uri uri = request.RequestUri ?? throw new InvalidOperationException("A call with no address.");
        return uri.GetLeftPart(UriPartial.Path) switch
        {
            $"{TmsOrigin}/" => StubAnswers.HateoasJson(new DiscoveryResponse("tms")
            {
                Links = AcceptsTheToken
                    ?
                    [
                        new LinkDto(StatsHref, Rels.TranslationStats, "GET"),
                        new LinkDto($"{TmsOrigin}/advertised/contributions", Rels.ContributionDataExport, "GET"),
                        .. CatalogAnswer is null ? [] : new[] { new LinkDto(CatalogHref, Rels.CatalogCategories, "GET") }
                    ]
                    : []
            }),
            StatsHref when AcceptsTheToken => StubAnswers.HateoasJson(new TranslationStatsResponse(4, 3, 2, 1, 0)),
            StatsHref => Refuse(),
            CatalogHref when CatalogAnswer is not null => await CatalogAnswer().WaitAsync(cancellationToken),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        };
    }

    private HttpResponseMessage Refuse()
    {
        Interlocked.Increment(ref _unauthorized);
        return new HttpResponseMessage(HttpStatusCode.Unauthorized);
    }
}
