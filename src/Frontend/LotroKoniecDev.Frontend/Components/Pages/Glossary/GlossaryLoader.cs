using LotroKoniecDev.Frontend.Infrastructure.Discovery;
using LotroKoniecDev.Frontend.Infrastructure.Errors;
using LotroKoniecDev.Frontend.Infrastructure.Hateoas;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients.TranslationSystemHttpClients;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Glossary;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using Microsoft.AspNetCore.WebUtilities;

namespace LotroKoniecDev.Frontend.Components.Pages.Glossary;

/// <summary>
/// The glossary pages' calls to the TMS (spec 0024). The list's links are both the permission and the URL to
/// call, so a plain translator's page draws no form. A thin class, so a bUnit test can drive the pages through
/// a substituted loader.
/// </summary>
internal sealed class GlossaryLoader
{
    private readonly IDiscoveryCache _discoveryCache;
    private readonly ITranslationSystemClient _client;

    public async Task<ApiResult<PaginationResponse<GlossaryEntryResponse>>> ListAsync(
        ListGlossaryEntriesRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        ApiResult<string> href = await _discoveryCache.ResolveTranslationSystemHrefAsync(Rels.Glossary, cancellationToken);
        if (href.IsFailure)
        {
            return ApiResult.Failure<PaginationResponse<GlossaryEntryResponse>>(href.ProblemDetails!);
        }

        return await _client.GetApiResultAsync<PaginationResponse<GlossaryEntryResponse>>(
            QueryHelpers.AddQueryString(href.Value, request.ToQueryParameters()),
            cancellationToken);
    }

    /// <summary>
    /// The list offers the history's address, so one short page of it is read first. A caller who may read
    /// the list always gets that link.
    /// </summary>
    public async Task<ApiResult<PaginationResponse<GlossaryChangeResponse>>> ListChangesAsync(
        ListGlossaryChangesRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        ApiResult<PaginationResponse<GlossaryEntryResponse>> entries =
            await ListAsync(new ListGlossaryEntriesRequest(PageSize: 1), cancellationToken);
        if (entries.IsFailure)
        {
            return ApiResult.Failure<PaginationResponse<GlossaryChangeResponse>>(entries.ProblemDetails!);
        }

        if (entries.Value.Links.FindLink(Rels.History) is not { } historyLink)
        {
            return ApiResult.Failure<PaginationResponse<GlossaryChangeResponse>>(ApiProblemCopy.FrontendAuthored(
                "Historia glosariusza jest niedostępna.", status: StatusCodes.Status403Forbidden));
        }

        return await _client.GetApiResultAsync<PaginationResponse<GlossaryChangeResponse>>(
            QueryHelpers.AddQueryString(historyLink.Href, request.ToQueryParameters()),
            cancellationToken);
    }

    public Task<ApiResult<GlossaryEntryResponse>> CreateAsync(
        string createHref,
        CreateGlossaryEntryRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(createHref);
        ArgumentNullException.ThrowIfNull(request);

        return _client.PostApiResultAsync<GlossaryEntryResponse>(createHref, request, cancellationToken);
    }

    public Task<ApiResult<GlossaryEntryResponse>> UpdateAsync(
        string updateHref,
        UpdateGlossaryEntryRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(updateHref);
        ArgumentNullException.ThrowIfNull(request);

        return _client.PutApiResultAsync<GlossaryEntryResponse>(updateHref, request, cancellationToken);
    }

    public Task<ApiResult> RemoveAsync(string deleteHref, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deleteHref);

        return _client.DeleteApiResultAsync(deleteHref, cancellationToken);
    }

    public Task<ApiResult<ImportGlossaryEntriesResponse>> ImportAsync(
        string importHref,
        ImportGlossaryEntriesRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(importHref);
        ArgumentNullException.ThrowIfNull(request);

        return _client.PostApiResultAsync<ImportGlossaryEntriesResponse>(importHref, request, cancellationToken);
    }

    public GlossaryLoader(IDiscoveryCache discoveryCache, ITranslationSystemClient client)
    {
        _discoveryCache = discoveryCache;
        _client = client;
    }
}
