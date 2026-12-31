using LotroKoniecDev.Hateoas.ContentNegotiation;
using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Enums;
using LotroKoniecDev.SharedKernel.Messaging;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.API.Auth;
using LotroKoniecDev.TranslationSystem.API.Common;
using LotroKoniecDev.TranslationSystem.API.Extensions;
using LotroKoniecDev.TranslationSystem.API.Hateoas.CatalogEntryAggregateFactories;
using LotroKoniecDev.TranslationSystem.API.Hateoas.PaginationLinkFactories;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Services;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.CatalogEntryAggregate;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;

/// <summary>
/// The entries of one kind with their progress (spec 0008). Only signed-in people may read it, because the texts
/// belong to the maker of the game (#1955).
/// </summary>
internal sealed class ListCatalogEntries : IEndpoint
{
    /// <summary>
    /// <see cref="ListCatalogEntriesRequest"/> already holds the page limits, and the endpoint is the only place
    /// that builds this query.
    /// </summary>
    internal sealed record Query(
        string? Kind,
        string? Category,
        string? Zone,
        string? Search,
        CatalogEntryProgressFilter? Progress,
        string? Sort,
        int Page,
        int PageSize)
        : IQuery<Result<PaginationResponse<CatalogEntryListItemResponse>>>, IPaginationable, ISortable;

    internal sealed class Handler : IQueryHandler<Query, Result<PaginationResponse<CatalogEntryListItemResponse>>>
    {
        private readonly IApplicationReadDbContext _readDbContext;
        private readonly CatalogProgressSnapshot _progressSnapshot;

        public async ValueTask<Result<PaginationResponse<CatalogEntryListItemResponse>>> Handle(
            Query query,
            CancellationToken cancellationToken)
        {
            // Binding takes a number, and it joins a comma list with OR, so progress=7 and two filters at once arrive
            // here as an undefined value.
            if (query.Progress is { } progress && !Enum.IsDefined(progress))
            {
                return Result.Failure<PaginationResponse<CatalogEntryListItemResponse>>(new Error(
                    "CatalogEntries.UnknownProgress",
                    $"Progress '{progress}' is not supported; use Untouched, InProgress or Complete.",
                    TypeOfError.Validation));
            }

            string? kind = await CatalogQueryText.FindStoredKindAsync(_readDbContext, query.Kind, cancellationToken);
            if (kind is null)
            {
                return Result.Success(PageOf(query, [], totalCount: 0));
            }

            IQueryable<CatalogEntryReadModel> filtered = await FilterAsync(query, kind, cancellationToken);

            // Only the DIDs, so the counters are read for the entries of the page alone. A DID and a kind still name
            // the entry when an import gives it a new id before the last statement (ADR-0086 §3).
            int totalCount;
            List<int> pageDids;
            if (query.Progress is null && !CatalogEntryListOrder.NeedsProgress(query.Sort))
            {
                totalCount = await filtered.CountAsync(cancellationToken);
                pageDids = await CatalogEntryListOrder.Sort(filtered, query.Sort)
                    .Select(entry => entry.Did)
                    .ApplyPagination(query.Page, query.PageSize)
                    .ToListAsync(cancellationToken);
            }
            else
            {
                List<int> dids = await FindDidsByProgressAsync(query, kind, filtered, cancellationToken);
                totalCount = dids.Count;
                pageDids = [.. dids.AsQueryable().ApplyPagination(query.Page, query.PageSize)];
            }

            List<CatalogEntryListItemResponse> items = await CatalogEntryProgress
                .CountedIn(
                    _readDbContext,
                    _readDbContext.CatalogEntries.Where(entry => entry.Kind == kind && pageDids.Contains(entry.Did)))
                .Select(row => new CatalogEntryListItemResponse(
                    row.Entry.Did,
                    row.Entry.Kind,
                    row.Entry.Name,
                    row.Entry.Category,
                    row.Entry.Level,
                    new CatalogEntryProgressResponse(
                        row.TotalSlots,
                        row.Approved,
                        row.Draft,
                        row.NeedsReview,
                        row.Untranslated,
                        row.MissingSlots)))
                .ToListAsync(cancellationToken);

            return Result.Success(PageOf(
                query,
                [.. pageDids.Join(items, did => did, item => item.Did, (_, item) => item)],
                totalCount));
        }

        public Handler(IApplicationReadDbContext readDbContext, CatalogProgressSnapshot progressSnapshot)
        {
            _readDbContext = readDbContext;
            _progressSnapshot = progressSnapshot;
        }

        private async Task<IQueryable<CatalogEntryReadModel>> FilterAsync(
            Query query,
            string kind,
            CancellationToken cancellationToken)
        {
            IQueryable<CatalogEntryReadModel> filtered = _readDbContext.CatalogEntries.Where(entry => entry.Kind == kind);

            string category = CatalogQueryText.Clean(query.Category);
            if (category.Length > 0)
            {
                filtered = filtered.Where(entry => entry.Category == category);
            }

            string zone = CatalogQueryText.Clean(query.Zone);
            if (zone.Length > 0)
            {
                string[] categoriesOfTheZone = await FindCategoriesOfZoneAsync(zone, cancellationToken);
                filtered = filtered.Where(entry => categoriesOfTheZone.Contains(entry.Category!));
            }

            string search = CatalogQueryText.Clean(query.Search);
            if (search.Length > 0)
            {
                string pattern = LikePattern.Containing(search);
                filtered = filtered.Where(entry => EF.Functions.ILike(entry.Name, pattern, LikePattern.EscapeCharacter));
            }

            return filtered;
        }

        /// <summary>
        /// Of the quests and the deeds together, because the names of the quests help to place the deeds. None for a
        /// zone we do not have, so its list is empty, like the one of an unknown kind.
        /// </summary>
        private async Task<string[]> FindCategoriesOfZoneAsync(string zone, CancellationToken cancellationToken)
        {
            List<CatalogCategoryCount> counts = await CatalogCategoryCounts.ReadAsync(_readDbContext, cancellationToken);
            string[] categories = [.. counts.Select(count => count.Category).Distinct()];
            IReadOnlyDictionary<string, CatalogCategoryPlace> places = CatalogCategoryPlaces.Of(categories);
            string foldedZone = CatalogCategoryPlaces.Fold(zone);

            return
            [
                .. categories.Where(category =>
                    places[category].Zone is { } name && CatalogCategoryPlaces.Fold(name) == foldedZone)
            ];
        }

        /// <summary>
        /// Reads every filtered entry and adds the held progress in memory (#1968). Counting their texts here would
        /// take up to 4 seconds on a small database.
        /// </summary>
        private async Task<List<int>> FindDidsByProgressAsync(
            Query query,
            string kind,
            IQueryable<CatalogEntryReadModel> filtered,
            CancellationToken cancellationToken)
        {
            CatalogProgressNumbers held = await _progressSnapshot.GetAsync(cancellationToken);

            List<CatalogEntryListRow> rows = await CatalogEntryListOrder.Sort(filtered, query.Sort)
                .Select(entry => new CatalogEntryListRow(entry.Did, entry.Category, entry.Level, entry.Name))
                .ToListAsync(cancellationToken);

            return
            [
                .. CatalogEntryListOrder
                    .SortByProgress(
                        rows.Where(row => CountsOf(row).Matches(query.Progress)),
                        query.Sort,
                        row => CountsOf(row).ApprovedShare)
                    .Select(row => row.Did)
            ];

            CatalogEntryCounts CountsOf(CatalogEntryListRow row) => held.ByEntry.GetValueOrDefault((kind, row.Did));
        }

        private static PaginationResponse<CatalogEntryListItemResponse> PageOf(
            Query query,
            IReadOnlyList<CatalogEntryListItemResponse> items,
            int totalCount) => new()
        {
            Items = items,
            Page = query.Page,
            PageSize = query.PageSize,
            TotalCount = totalCount
        };
    }

    public void MapEndpoint(IEndpointRouteBuilder endpointRouteBuilder)
    {
        endpointRouteBuilder.MapGet("/api/v1/catalog-entries", async (
                [AsParameters] ListCatalogEntriesRequest request,
                IQueryHandler<Query, Result<PaginationResponse<CatalogEntryListItemResponse>>> handler,
                ICatalogEntryAggregateLinkFactory catalogEntryLinkFactory,
                IPaginationLinkFactory paginationLinkFactory,
                CancellationToken cancellationToken) =>
            {
                Query query = new(
                    request.Kind,
                    request.Category,
                    request.Zone,
                    request.Search,
                    request.Progress,
                    request.Sort,
                    request.Page,
                    request.PageSize);

                Result<PaginationResponse<CatalogEntryListItemResponse>> result = await handler.Handle(query, cancellationToken);

                if (result.IsFailure)
                {
                    return Results.Problem(result.Error.ToProblemDetails());
                }

                return HateoasResults.Ok(result.Value, async paged =>
                {
                    foreach (CatalogEntryListItemResponse item in paged.Items)
                    {
                        item.Links = await catalogEntryLinkFactory.CreateCatalogEntryLinksAsync(item.Kind, item.Did);
                    }

                    paged.Links = await paginationLinkFactory.CreatePaginationLinksAsync(
                        nameof(ListCatalogEntries), paged, request.ToQueryParameters);
                });
            })
            .WithName(nameof(ListCatalogEntries))
            .WithTags("CatalogEntries")
            .RequireAuthorization(AuthorizationPolicies.RequireTranslatorRole)
            .Produces<PaginationResponse<CatalogEntryListItemResponse>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest);
    }
}
