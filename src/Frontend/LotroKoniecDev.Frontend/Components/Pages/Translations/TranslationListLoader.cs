using LotroKoniecDev.Frontend.Infrastructure.Discovery;
using LotroKoniecDev.Frontend.Infrastructure.Errors;
using LotroKoniecDev.Frontend.Infrastructure.Hateoas;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients.TranslationSystemHttpClients;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;

namespace LotroKoniecDev.Frontend.Components.Pages.Translations;

/// <summary>
/// The translation list's calls to the TMS. The save, the bulk approve and the bulk send-back need the rels the
/// server gives only to the callers who may use them.
/// </summary>
internal sealed class TranslationListLoader
{
    private readonly IDiscoveryCache _discoveryCache;
    private readonly ITranslationSystemClient _client;

    public TranslationListLoader(IDiscoveryCache discoveryCache, ITranslationSystemClient client)
    {
        _discoveryCache = discoveryCache;
        _client = client;
    }

    public async Task<ApiResult<PaginationResponse<TranslationListItemResponse>>> LoadAsync(
        TranslationListQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        ApiResult<string> href = await _discoveryCache.ResolveTranslationSystemHrefAsync(
            Rels.Translations,
            cancellationToken);
        if (href.IsFailure)
        {
            return ApiResult.Failure<PaginationResponse<TranslationListItemResponse>>(href.ProblemDetails!);
        }

        return await _client.GetApiResultAsync<PaginationResponse<TranslationListItemResponse>>(
            query.ToApiUri(href.Value),
            cancellationToken);
    }

    /// <summary>
    /// Each item carries the proposal id and the row's last change time that the page rendered, so nobody
    /// approves a text the list did not show (spec 0014).
    /// </summary>
    public Task<ApiResult<BulkApproveTranslationsResponse>> BulkApproveAsync(
        string bulkApproveHref,
        IReadOnlyList<BulkApproveTranslationItem> items,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bulkApproveHref);
        ArgumentNullException.ThrowIfNull(items);

        return _client.PostApiResultAsync<BulkApproveTranslationsResponse>(
            bulkApproveHref,
            new BulkApproveTranslationsRequest(items),
            cancellationToken);
    }

    /// <summary>Each item carries its own reason and the proposal the page rendered (#1345).</summary>
    public Task<ApiResult<BulkRejectTranslationProposalsResponse>> BulkRejectAsync(
        string bulkRejectHref,
        IReadOnlyList<BulkRejectTranslationProposalItem> items,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bulkRejectHref);
        ArgumentNullException.ThrowIfNull(items);

        return _client.PostApiResultAsync<BulkRejectTranslationProposalsResponse>(
            bulkRejectHref,
            new BulkRejectTranslationProposalsRequest(items),
            cancellationToken);
    }

    /// <summary>
    /// The row a save from the list is for (#1493). The list is not loaded on that post. Only the row offers
    /// its save address (#1588), and it carries the English and the glossary terms for the check before the
    /// save (spec 0024).
    /// </summary>
    public async Task<ApiResult<TranslationDetailResponse>> LoadRowAsync(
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

    /// <summary>
    /// Follows the <c>upsert</c> href the row offers (#1588). A row with no link gives the refusal its status
    /// calls for and sends nothing. <paramref name="seenTextTag"/> is the tag the form rendered, never the
    /// tag of <paramref name="row"/>, which was read after the post (#1589).
    /// </summary>
    public async Task<ApiResult<TranslationDetailResponse>> SaveAsync(
        TranslationDetailResponse row,
        string translatedText,
        string? seenTextTag,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(translatedText);

        if (row.Links.FindLink(Rels.Upsert) is not { } upsertLink)
        {
            return ApiResult.Failure<TranslationDetailResponse>(ApiProblemCopy.ReadOnlyRowRefusal(row.Status));
        }

        return await _client.PutApiResultAsync<TranslationDetailResponse>(
            upsertLink.Href,
            new SaveTranslatedTextRequest(translatedText),
            seenTextTag,
            cancellationToken);
    }
}
