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
/// The translation list's calls to the TMS. The <c>translations</c> rel is open to anyone, like the page;
/// the save and the bulk approve need the rels the server gives only to the callers who may use them.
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

    /// <summary>
    /// A row's save from the list (#1493). The list is not loaded on that post, so the row is read first and
    /// the save follows the <c>upsert</c> href it offers (#1588). A row that cannot be read gives its load
    /// problem, and a row with no link the refusal its status calls for; neither sends a save.
    /// </summary>
    public async Task<ApiResult<TranslationDetailResponse>> SaveAsync(
        TranslationId id,
        string translatedText,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(translatedText);

        ApiResult<string> collectionHref = await _discoveryCache.ResolveTranslationSystemHrefAsync(
            Rels.Translations,
            cancellationToken);
        if (collectionHref.IsFailure)
        {
            return ApiResult.Failure<TranslationDetailResponse>(collectionHref.ProblemDetails!);
        }

        ApiResult<TranslationDetailResponse> row = await _client.GetApiResultAsync<TranslationDetailResponse>(
            TranslationDetailUri.For(collectionHref.Value, id),
            cancellationToken);
        if (row.IsFailure)
        {
            return row;
        }

        if (row.Value.Links.FindLink(Rels.Upsert) is not { } upsertLink)
        {
            return ApiResult.Failure<TranslationDetailResponse>(ApiProblemCopy.ReadOnlyRowRefusal(row.Value.Status));
        }

        return await _client.PutApiResultAsync<TranslationDetailResponse>(
            upsertLink.Href,
            new SaveTranslatedTextRequest(translatedText),
            cancellationToken);
    }
}
