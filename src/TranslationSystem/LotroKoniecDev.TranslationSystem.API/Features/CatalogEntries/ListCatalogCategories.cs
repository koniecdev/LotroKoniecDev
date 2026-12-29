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
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;

/// <summary>
/// The categories of one kind in alphabetical order, for the filter of the catalog list (spec 0008). An entry with
/// no category adds none. Only signed-in people may read it, like the list.
/// </summary>
internal sealed class ListCatalogCategories : IEndpoint
{
    internal sealed record Query(string? Kind) : IQuery<Result<IReadOnlyList<string>>>;

    internal sealed class Handler : IQueryHandler<Query, Result<IReadOnlyList<string>>>
    {
        private readonly IApplicationReadDbContext _readDbContext;

        public async ValueTask<Result<IReadOnlyList<string>>> Handle(Query query, CancellationToken cancellationToken)
        {
            string? kind = await CatalogQueryText.FindStoredKindAsync(_readDbContext, query.Kind, cancellationToken);
            if (kind is null)
            {
                return Result.Success<IReadOnlyList<string>>([]);
            }

            List<string> categories = await _readDbContext.CatalogEntries
                .Where(entry => entry.Kind == kind && entry.Category != null)
                .Select(entry => entry.Category!)
                .Distinct()
                .OrderBy(category => category)
                .ToListAsync(cancellationToken);

            return Result.Success<IReadOnlyList<string>>(categories);
        }

        public Handler(IApplicationReadDbContext readDbContext)
        {
            _readDbContext = readDbContext;
        }
    }

    public void MapEndpoint(IEndpointRouteBuilder endpointRouteBuilder)
    {
        endpointRouteBuilder.MapGet("/api/v1/catalog-entries/categories", async (
                [AsParameters] ListCatalogCategoriesRequest request,
                IQueryHandler<Query, Result<IReadOnlyList<string>>> handler,
                ICatalogEntryAggregateLinkFactory catalogEntryLinkFactory,
                CancellationToken cancellationToken) =>
            {
                Result<IReadOnlyList<string>> result = await handler.Handle(new Query(request.Kind), cancellationToken);

                if (result.IsFailure)
                {
                    return Results.Problem(result.Error.ToProblemDetails());
                }

                CollectionResponse<string> response = new() { Items = result.Value };

                return HateoasResults.Ok(response, async collection =>
                    collection.Links = await catalogEntryLinkFactory.CreateCategoryListLinksAsync(request.Kind));
            })
            .WithName(nameof(ListCatalogCategories))
            .WithTags("CatalogEntries")
            .RequireAuthorization(AuthorizationPolicies.RequireTranslatorRole)
            .Produces<CollectionResponse<string>>(StatusCodes.Status200OK);
    }
}
