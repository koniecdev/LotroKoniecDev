using LotroKoniecDev.AuthSystem.Contracts.Features.SecurityEvents;
using LotroKoniecDev.AuthSystem.Contracts.Hateoas;
using LotroKoniecDev.Frontend.Infrastructure.Discovery;
using LotroKoniecDev.Frontend.Infrastructure.Errors;
using LotroKoniecDev.Frontend.Infrastructure.Hateoas;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients.AuthSystemHttpClients;
using LotroKoniecDev.Hateoas.Abstractions;
using AuthDiscoveryResponse = LotroKoniecDev.AuthSystem.Contracts.Discovery.DiscoveryResponse;

namespace LotroKoniecDev.Frontend.Components.Pages.SecurityEvents;

/// <summary>
/// The security trail page's calls to the sign-in server (ADR-0075). The <c>security-events</c> rel is both
/// the permission and the URL to call: the server offers it only to an admin (ADR-0040). A thin class, so
/// a bUnit test can drive the page through a substituted loader.
/// </summary>
internal sealed class SecurityEventsLoader
{
    private readonly IDiscoveryCache _discoveryCache;
    private readonly IAuthSystemClient _client;

    public SecurityEventsLoader(IDiscoveryCache discoveryCache, IAuthSystemClient client)
    {
        _discoveryCache = discoveryCache;
        _client = client;
    }

    /// <summary>
    /// A missing rel is a refusal, never a path composed here (#610).
    /// </summary>
    public async Task<ApiResult<string>> ResolveSearchHrefAsync(CancellationToken cancellationToken = default)
    {
        ApiResult<AuthDiscoveryResponse> discoveryResult =
            await _discoveryCache.GetAuthSystemDiscoveryAsync(cancellationToken);
        if (discoveryResult.IsFailure)
        {
            return ApiResult.Failure<string>(discoveryResult.ProblemDetails!);
        }

        LinkDto? searchLink = discoveryResult.Value.Links.FindLink(Rels.SecurityEvents);
        if (searchLink is null)
        {
            return ApiResult.Failure<string>(ApiProblemCopy.FrontendAuthored(
                "Dziennik bezpieczeństwa jest niedostępny",
                "Serwer logowania udostępnia go tylko administratorowi.",
                StatusCodes.Status403Forbidden));
        }

        return ApiResult.Success(searchLink.Href);
    }

    public Task<ApiResult<SecurityEventsResponse>> SearchAsync(
        string searchHref,
        SearchSecurityEventsRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(searchHref);
        ArgumentNullException.ThrowIfNull(request);

        return _client.PostApiResultAsync<SecurityEventsResponse>(searchHref, request, cancellationToken);
    }
}
