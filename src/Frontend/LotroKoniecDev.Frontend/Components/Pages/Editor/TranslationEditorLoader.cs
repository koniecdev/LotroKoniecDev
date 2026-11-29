using System.Globalization;
using LotroKoniecDev.Frontend.Components.Pages.Translations;
using LotroKoniecDev.Frontend.Infrastructure.Discovery;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients.TranslationSystemHttpClients;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;

namespace LotroKoniecDev.Frontend.Components.Pages.Editor;

/// <summary>
/// The editor's calls to the TMS. Save, approve and the same-text panel follow the hrefs the loaded row
/// offers, so the server alone decides who may do what (spec 0002). A thin class, so a bUnit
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
            DetailUri(collectionHref.Value, id),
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
    /// For the one case with no row to offer the link: a resubmit whose row could not be loaded again.
    /// </summary>
    public Task<ApiResult<string>> ResolveCollectionUpsertHrefAsync(CancellationToken cancellationToken = default)
    {
        return _discoveryCache.ResolveTranslationSystemHrefAsync(Rels.Upsert, cancellationToken);
    }

    /// <summary>The row is named by <c>(FileId, GossipId)</c> in the body.</summary>
    public Task<ApiResult<TranslationDetailResponse>> SaveAsync(
        string upsertHref,
        UpsertTranslationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(upsertHref);
        ArgumentNullException.ThrowIfNull(request);

        return _client.PutApiResultAsync<TranslationDetailResponse>(
            upsertHref,
            request,
            cancellationToken);
    }

    /// <summary>
    /// Follows the panel's <c>fill-identical</c> href (#1587). The website never retries it and gives it the
    /// upload's time limit, because one attempt can write thousands of rows.
    /// </summary>
    public Task<ApiResult<FillIdenticalTranslationsResponse>> FillIdenticalAsync(
        string fillIdenticalHref,
        FillIdenticalTranslationsRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fillIdenticalHref);
        ArgumentNullException.ThrowIfNull(request);

        return _client.PostApiResultAsync<FillIdenticalTranslationsResponse>(
            fillIdenticalHref,
            request,
            cancellationToken);
    }

    /// <summary>
    /// The request names the proposal and the row's last change time that the page rendered, never values
    /// read again after the post: those would compare the current row with itself (spec 0014).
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

    /// <summary>
    /// The one place this frontend assumes something about the API's URLs, a limited exception to
    /// ADR-0041. The <c>/editor/{id}</c> route hands over an id, not a link, and the service document has
    /// no templated per-row rel. It would break if the <c>translations</c> link gained a query string.
    /// </summary>
    private static string DetailUri(string collectionHref, TranslationId id) =>
        string.Create(CultureInfo.InvariantCulture, $"{collectionHref.TrimEnd('/')}/{id.Value}");
}
