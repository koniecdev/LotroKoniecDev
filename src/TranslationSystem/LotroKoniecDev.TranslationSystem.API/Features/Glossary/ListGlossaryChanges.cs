using LotroKoniecDev.Hateoas.ContentNegotiation;
using LotroKoniecDev.SharedKernel.Messaging;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.API.Auth;
using LotroKoniecDev.TranslationSystem.API.Common;
using LotroKoniecDev.TranslationSystem.API.Extensions;
using LotroKoniecDev.TranslationSystem.API.Hateoas.PaginationLinkFactories;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Glossary;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.GlossaryEntryAggregate;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.API.Features.Glossary;

/// <summary>
/// The history of the glossary or of one entry, newest first (spec 0024). It shows the removed entries too:
/// nothing else does.
/// </summary>
internal sealed class ListGlossaryChanges : IEndpoint
{
    /// <summary>
    /// <see cref="ListGlossaryChangesRequest"/> already holds the page limits, and the endpoint is the only
    /// place that builds this query. An id that names no entry gives an empty page.
    /// </summary>
    internal sealed record Query(GlossaryEntryId? EntryId, int Page, int PageSize)
        : IQuery<Result<PaginationResponse<GlossaryChangeResponse>>>, IPaginationable;

    internal sealed class Handler : IQueryHandler<Query, Result<PaginationResponse<GlossaryChangeResponse>>>
    {
        private readonly IApplicationReadDbContext _readDbContext;

        public Handler(IApplicationReadDbContext readDbContext)
        {
            _readDbContext = readDbContext;
        }

        public async ValueTask<Result<PaginationResponse<GlossaryChangeResponse>>> Handle(
            Query query,
            CancellationToken cancellationToken)
        {
            IQueryable<GlossaryChangeReadModel> filtered = _readDbContext.GlossaryChanges;
            if (query.EntryId is { } entryId)
            {
                filtered = filtered.Where(change => change.EntryId == entryId);
            }

            int totalCount = await filtered.CountAsync(cancellationToken);

            // The id breaks a tie, because one import gives all its entries the same time.
            List<GlossaryChangeResponse> items = await filtered
                .OrderByDescending(change => change.ChangedAt)
                .ThenByDescending(change => change.Id)
                .ApplyPagination(query.Page, query.PageSize)
                .Select(GlossaryProjections.ToChangeResponse)
                .ToListAsync(cancellationToken);

            return Result.Success(new PaginationResponse<GlossaryChangeResponse>
            {
                Items = items,
                Page = query.Page,
                PageSize = query.PageSize,
                TotalCount = totalCount
            });
        }
    }

    public void MapEndpoint(IEndpointRouteBuilder endpointRouteBuilder)
    {
        endpointRouteBuilder.MapGet("/api/v1/glossary/changes", async (
                [AsParameters] ListGlossaryChangesRequest request,
                IQueryHandler<Query, Result<PaginationResponse<GlossaryChangeResponse>>> handler,
                IPaginationLinkFactory paginationLinkFactory,
                CancellationToken cancellationToken) =>
            {
                GlossaryEntryId? entryId = request.EntryId is { } id ? GlossaryEntryId.FromValue(id) : null;
                Query query = new(entryId, request.Page, request.PageSize);

                Result<PaginationResponse<GlossaryChangeResponse>> result = await handler.Handle(query, cancellationToken);

                return result.IsSuccess
                    ? HateoasResults.Ok(result.Value, async paged =>
                        paged.Links = await paginationLinkFactory.CreatePaginationLinksAsync(
                            nameof(ListGlossaryChanges), paged, request.ToQueryParameters))
                    : Results.Problem(result.Error.ToProblemDetails());
            })
            .WithName(nameof(ListGlossaryChanges))
            .WithTags("Glossary")
            .RequireAuthorization(AuthorizationPolicies.RequireTranslatorRole)
            .Produces<PaginationResponse<GlossaryChangeResponse>>(StatusCodes.Status200OK);
    }
}
