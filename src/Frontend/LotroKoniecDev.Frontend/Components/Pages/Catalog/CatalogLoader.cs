using LotroKoniecDev.Frontend.Infrastructure.Discovery;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients.TranslationSystemHttpClients;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using Microsoft.AspNetCore.WebUtilities;

namespace LotroKoniecDev.Frontend.Components.Pages.Catalog;

/// <summary>
/// The catalog pages' calls to the TMS (spec 0008). A thin class, so a bUnit test can drive a page through a
/// substituted client.
/// </summary>
internal sealed class CatalogLoader
{
    private readonly IDiscoveryCache _discoveryCache;
    private readonly ITranslationSystemClient _client;

    /// <summary>The groups and the zones of the start page. „Panel” adds up their numbers (#372).</summary>
    public async Task<ApiResult<CollectionResponse<CatalogCategoryGroupResponse>>> LoadCategoriesAsync(
        CancellationToken cancellationToken = default)
    {
        ApiResult<string> href = await _discoveryCache.ResolveTranslationSystemHrefAsync(
            Rels.CatalogCategories,
            cancellationToken);
        if (href.IsFailure)
        {
            return ApiResult.Failure<CollectionResponse<CatalogCategoryGroupResponse>>(href.ProblemDetails!);
        }

        return await _client.GetApiResultAsync<CollectionResponse<CatalogCategoryGroupResponse>>(
            href.Value,
            cancellationToken);
    }

    public async Task<ApiResult<PaginationResponse<CatalogEntryListItemResponse>>> LoadEntriesAsync(
        ListCatalogEntriesRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        ApiResult<string> href = await _discoveryCache.ResolveTranslationSystemHrefAsync(
            Rels.CatalogEntries,
            cancellationToken);
        if (href.IsFailure)
        {
            return ApiResult.Failure<PaginationResponse<CatalogEntryListItemResponse>>(href.ProblemDetails!);
        }

        return await _client.GetApiResultAsync<PaginationResponse<CatalogEntryListItemResponse>>(
            QueryHelpers.AddQueryString(href.Value, request.ToQueryParameters()),
            cancellationToken);
    }

    public async Task<ApiResult<CatalogEntryDetailResponse>> LoadEntryAsync(
        string kind,
        int did,
        CancellationToken cancellationToken = default)
    {
        ApiResult<string> href = await _discoveryCache.ResolveTranslationSystemHrefAsync(
            Rels.CatalogEntries,
            cancellationToken);
        if (href.IsFailure)
        {
            return ApiResult.Failure<CatalogEntryDetailResponse>(href.ProblemDetails!);
        }

        return await _client.GetApiResultAsync<CatalogEntryDetailResponse>(
            CatalogEntryDetailUri.For(href.Value, kind, did),
            cancellationToken);
    }

    /// <summary>
    /// Each item carries the proposal and the row's last change time that the page rendered, so nobody approves a
    /// text the page did not show (spec 0014). A quest can have more rows than one request takes, so they go out in
    /// parts, one after another, and the first part that fails is the last one sent.
    /// </summary>
    public async Task<CatalogApprovalResult> ApproveAsync(
        string bulkApproveHref,
        IReadOnlyList<BulkApproveTranslationItem> items,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bulkApproveHref);
        ArgumentNullException.ThrowIfNull(items);

        int approved = 0;
        int skipped = 0;
        foreach (BulkApproveTranslationItem[] part in items.Chunk(BulkApproveTranslationsRequest.MaxItems))
        {
            ApiResult<BulkApproveTranslationsResponse> answer =
                await _client.PostApiResultAsync<BulkApproveTranslationsResponse>(
                    bulkApproveHref,
                    new BulkApproveTranslationsRequest(part),
                    cancellationToken);
            if (answer.IsFailure)
            {
                return new CatalogApprovalResult(approved, skipped, answer.ProblemDetails);
            }

            approved += answer.Value.Approved;
            skipped += answer.Value.Skipped;
        }

        return new CatalogApprovalResult(approved, skipped, Problem: null);
    }

    public CatalogLoader(IDiscoveryCache discoveryCache, ITranslationSystemClient client)
    {
        _discoveryCache = discoveryCache;
        _client = client;
    }
}
