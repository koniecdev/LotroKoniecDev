using LotroKoniecDev.Hateoas.ContentNegotiation;
using LotroKoniecDev.SharedKernel.Messaging;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.API.Auth;
using LotroKoniecDev.TranslationSystem.API.Common;
using LotroKoniecDev.TranslationSystem.API.Extensions;
using LotroKoniecDev.TranslationSystem.API.Hateoas.CatalogEntryAggregateFactories;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;

namespace LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;

/// <summary>
/// The start page of the catalog: every category of the quests and deeds in its zone or group, with its levels, its
/// entries and its progress (spec 0008). An entry with no category is not in it. Only signed-in people may read it,
/// like the list.
/// </summary>
internal sealed class ListCatalogCategories : IEndpoint
{
    internal sealed record Query : IQuery<Result<IReadOnlyList<CatalogCategoryGroupResponse>>>;

    internal sealed class Handler : IQueryHandler<Query, Result<IReadOnlyList<CatalogCategoryGroupResponse>>>
    {
        private readonly IApplicationReadDbContext _readDbContext;
        private readonly CatalogProgressSnapshot _progressSnapshot;

        public async ValueTask<Result<IReadOnlyList<CatalogCategoryGroupResponse>>> Handle(
            Query query,
            CancellationToken cancellationToken)
        {
            // First, because right after a start it waits for a count, and the names must be the newest ones.
            CatalogProgressNumbers progress = await _progressSnapshot.GetAsync(cancellationToken);
            List<CatalogCategoryCount> counts = await CatalogCategoryCounts.ReadAsync(_readDbContext, cancellationToken);

            return Result.Success(CatalogCategoryTree.Of(counts, progress.ByCategory));
        }

        public Handler(IApplicationReadDbContext readDbContext, CatalogProgressSnapshot progressSnapshot)
        {
            _readDbContext = readDbContext;
            _progressSnapshot = progressSnapshot;
        }
    }

    public void MapEndpoint(IEndpointRouteBuilder endpointRouteBuilder)
    {
        endpointRouteBuilder.MapGet("/api/v1/catalog-entries/categories", async (
                IQueryHandler<Query, Result<IReadOnlyList<CatalogCategoryGroupResponse>>> handler,
                ICatalogEntryAggregateLinkFactory catalogEntryLinkFactory,
                CancellationToken cancellationToken) =>
            {
                Result<IReadOnlyList<CatalogCategoryGroupResponse>> result =
                    await handler.Handle(new Query(), cancellationToken);

                if (result.IsFailure)
                {
                    return Results.Problem(result.Error.ToProblemDetails());
                }

                CollectionResponse<CatalogCategoryGroupResponse> response = new() { Items = result.Value };

                return HateoasResults.Ok(response, async collection =>
                    collection.Links = await catalogEntryLinkFactory.CreateCategoryListLinksAsync());
            })
            .WithName(nameof(ListCatalogCategories))
            .WithTags("CatalogEntries")
            .RequireAuthorization(AuthorizationPolicies.RequireTranslatorRole)
            .Produces<CollectionResponse<CatalogCategoryGroupResponse>>(StatusCodes.Status200OK);
    }
}
