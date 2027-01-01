using LotroKoniecDev.Frontend.Components.Pages.Translations;
using LotroKoniecDev.Frontend.Infrastructure.Discovery;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients.TranslationSystemHttpClients;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using Microsoft.AspNetCore.WebUtilities;

namespace LotroKoniecDev.Frontend.Components.Pages.Editor;

/// <summary>
/// The editor's calls to the TMS. Save, approve, the same-text panel, the history and the catalog entry follow the
/// hrefs the loaded row offers, so the server alone decides who may do what (spec 0002). A thin class, so a bUnit
/// test can drive the editor through a substituted loader.
/// </summary>
internal sealed class TranslationEditorLoader
{
    private readonly IDiscoveryCache _discoveryCache;
    private readonly ITranslationSystemClient _client;

    public TranslationEditorLoader(IDiscoveryCache discoveryCache, ITranslationSystemClient client)
    {
        _discoveryCache = discoveryCache;
        _client = client;
    }

    public async Task<ApiResult<TranslationDetailResponse>> LoadAsync(
        TranslationId id,
        CancellationToken cancellationToken = default)
    {
        ApiResult<string> collectionHref = await _discoveryCache.ResolveTranslationSystemHrefAsync(
            Rels.Translations,
            cancellationToken);
        if (collectionHref.IsFailure)
        {
            return ApiResult.Failure<TranslationDetailResponse>(collectionHref.ProblemDetails!);
        }

        return await _client.GetApiResultAsync<TranslationDetailResponse>(
            TranslationDetailUri.For(collectionHref.Value, id),
            cancellationToken);
    }

    /// <summary>Follows the row's <c>same-source-text</c> href (#1347).</summary>
    public Task<ApiResult<SameSourceTextTranslationsResponse>> LoadSameSourceTextAsync(
        string sameSourceTextHref,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sameSourceTextHref);

        return _client.GetApiResultAsync<SameSourceTextTranslationsResponse>(sameSourceTextHref, cancellationToken);
    }

    /// <summary>Follows the row's <c>history</c> href (#50).</summary>
    public Task<ApiResult<PaginationResponse<TranslationHistoryEntryResponse>>> LoadHistoryAsync(
        string historyHref,
        int page,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(historyHref);

        return _client.GetApiResultAsync<PaginationResponse<TranslationHistoryEntryResponse>>(
            QueryHelpers.AddQueryString(historyHref, new ListTranslationHistoryRequest(page).ToQueryParameters()),
            cancellationToken);
    }

    /// <summary>Follows a membership's <c>catalog-entry</c> href (#371).</summary>
    public Task<ApiResult<CatalogEntryDetailResponse>> LoadCatalogEntryAsync(
        string catalogEntryHref,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(catalogEntryHref);

        return _client.GetApiResultAsync<CatalogEntryDetailResponse>(catalogEntryHref, cancellationToken);
    }

    /// <summary>
    /// The rows after <paramref name="place"/> in the list the editor came from (#1490, ADR-0077), read
    /// through the same <c>translations</c> rel as the list. The answer's page is the page they start on.
    /// </summary>
    public async Task<ApiResult<PaginationResponse<TranslationListItemResponse>>> LoadRowsAfterAsync(
        TranslationListQuery listQuery,
        string place,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(listQuery);
        ArgumentException.ThrowIfNullOrWhiteSpace(place);

        ApiResult<string> collectionHref = await _discoveryCache.ResolveTranslationSystemHrefAsync(
            Rels.Translations,
            cancellationToken);
        if (collectionHref.IsFailure)
        {
            return ApiResult.Failure<PaginationResponse<TranslationListItemResponse>>(collectionHref.ProblemDetails!);
        }

        return await _client.GetApiResultAsync<PaginationResponse<TranslationListItemResponse>>(
            listQuery.ToApiUri(collectionHref.Value, place),
            cancellationToken);
    }

    /// <summary>
    /// Follows the row's <c>upsert</c> href, the address of that row's text (#1588).
    /// <paramref name="seenTextTag"/> is the tag of the text the page rendered, never of one read after the
    /// post: that would compare the current text with itself (#1589).
    /// </summary>
    public Task<ApiResult<TranslationDetailResponse>> SaveAsync(
        string upsertHref,
        SaveTranslatedTextRequest request,
        string? seenTextTag,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(upsertHref);
        ArgumentNullException.ThrowIfNull(request);

        return _client.PutApiResultAsync<TranslationDetailResponse>(
            upsertHref,
            request,
            seenTextTag,
            cancellationToken);
    }

    /// <summary>
    /// Follows the panel's <c>fill-identical</c> href (#1587). The website never retries it and gives it the
    /// upload's time limit, because one attempt can write thousands of rows. <paramref name="seenTextTag"/> is
    /// the one <see cref="SaveAsync"/> takes.
    /// </summary>
    public Task<ApiResult<FillIdenticalTranslationsResponse>> FillIdenticalAsync(
        string fillIdenticalHref,
        FillIdenticalTranslationsRequest request,
        string? seenTextTag,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fillIdenticalHref);
        ArgumentNullException.ThrowIfNull(request);

        return _client.PostApiResultAsync<FillIdenticalTranslationsResponse>(
            fillIdenticalHref,
            request,
            seenTextTag,
            cancellationToken);
    }

    /// <summary>
    /// An approve, and a restore of an older version, whose href comes from the history (#50). The request
    /// names the proposal and the row's last change time that the page rendered, never values read again
    /// after the post: those would compare the current row with itself (spec 0014).
    /// </summary>
    public Task<ApiResult> ApproveAsync(
        string approveHref,
        ApproveTranslationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(approveHref);
        ArgumentNullException.ThrowIfNull(request);

        return _client.PostApiResultAsync(
            approveHref,
            request,
            cancellationToken);
    }

    /// <summary>Follows the waiting proposal's <c>reject</c> href, with the proposal the page rendered (#1345).</summary>
    public Task<ApiResult> RejectAsync(
        string rejectHref,
        RejectTranslationProposalRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rejectHref);
        ArgumentNullException.ThrowIfNull(request);

        return _client.PostApiResultAsync(
            rejectHref,
            request,
            cancellationToken);
    }
}
