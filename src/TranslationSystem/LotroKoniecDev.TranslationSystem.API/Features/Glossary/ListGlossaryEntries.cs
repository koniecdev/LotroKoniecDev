using LotroKoniecDev.Hateoas.ContentNegotiation;
using LotroKoniecDev.SharedKernel.Messaging;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.API.Auth;
using LotroKoniecDev.TranslationSystem.API.Common;
using LotroKoniecDev.TranslationSystem.API.Extensions;
using LotroKoniecDev.TranslationSystem.API.Hateoas.GlossaryEntryAggregateFactories;
using LotroKoniecDev.TranslationSystem.API.Hateoas.PaginationLinkFactories;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Glossary;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Texts;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.GlossaryEntryAggregate;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.API.Features.Glossary;

/// <summary>
/// The agreed terms in alphabetical order, without the removed ones (spec 0024). Every signed-in translator
/// reads them; only the links of a reviewer or the admin offer a change.
/// </summary>
internal sealed class ListGlossaryEntries : IEndpoint
{
    /// <summary>
    /// <see cref="ListGlossaryEntriesRequest"/> already holds the page limits, and the endpoint is the only
    /// place that builds this query.
    /// </summary>
    internal sealed record Query(string? Search, int Page, int PageSize)
        : IQuery<Result<PaginationResponse<GlossaryEntryResponse>>>, IPaginationable;

    internal sealed class Handler : IQueryHandler<Query, Result<PaginationResponse<GlossaryEntryResponse>>>
    {
        private readonly IApplicationReadDbContext _readDbContext;

        public async ValueTask<Result<PaginationResponse<GlossaryEntryResponse>>> Handle(
            Query query,
            CancellationToken cancellationToken)
        {
            IQueryable<GlossaryEntryReadModel> filtered = _readDbContext.GlossaryEntries
                .Where(entry => !entry.IsRemoved);

            // Cleaned as the stored texts are. PostgreSQL refuses a NUL in any text.
            string search = OneLineText.From(UnsupportedCharacters.RemoveFrom(query.Search ?? string.Empty));
            string flatSearch = GlossaryTermText.Flatten(search);
            if (flatSearch.Length > 0)
            {
                string pattern = LikePattern.Containing(search);

                // The English is stored in the signs of the game and compared without an outer „…”, so the search
                // reads its text the same way. A search for „…” alone looks for the sign.
                string literal = GlossaryTermText.LiteralOf(search);
                string englishPattern = LikePattern.Containing(literal.Length > 0 ? literal : flatSearch);

                filtered = filtered.Where(entry =>
                    EF.Functions.ILike(entry.EnglishTerm, englishPattern, LikePattern.EscapeCharacter)
                    || EF.Functions.ILike(entry.PolishTerm, pattern, LikePattern.EscapeCharacter)
                    || EF.Functions.ILike(entry.OtherPolishForms, pattern, LikePattern.EscapeCharacter)
                    || entry.Note != null && EF.Functions.ILike(entry.Note, pattern, LikePattern.EscapeCharacter));
            }

            int totalCount = await filtered.CountAsync(cancellationToken);

            List<GlossaryEntryResponse> items = await filtered
                .OrderBy(entry => entry.MatchText)
                .ThenBy(entry => entry.PolishTerm)
                .ThenBy(entry => entry.Id)
                .ApplyPagination(query.Page, query.PageSize)
                .Select(GlossaryProjections.ToEntryResponse)
                .ToListAsync(cancellationToken);

            return Result.Success(new PaginationResponse<GlossaryEntryResponse>
            {
                Items = items,
                Page = query.Page,
                PageSize = query.PageSize,
                TotalCount = totalCount
            });
        }

        public Handler(IApplicationReadDbContext readDbContext)
        {
            _readDbContext = readDbContext;
        }
    }

    public void MapEndpoint(IEndpointRouteBuilder endpointRouteBuilder)
    {
        endpointRouteBuilder.MapGet("/api/v1/glossary", async (
                [AsParameters] ListGlossaryEntriesRequest request,
                IQueryHandler<Query, Result<PaginationResponse<GlossaryEntryResponse>>> handler,
                IGlossaryEntryAggregateLinkFactory glossaryLinkFactory,
                IPaginationLinkFactory paginationLinkFactory,
                CancellationToken cancellationToken) =>
            {
                Query query = new(request.Search, request.Page, request.PageSize);

                Result<PaginationResponse<GlossaryEntryResponse>> result = await handler.Handle(query, cancellationToken);

                if (result.IsFailure)
                {
                    return Results.Problem(result.Error.ToProblemDetails());
                }

                return HateoasResults.Ok(result.Value, async paged =>
                {
                    foreach (GlossaryEntryResponse item in paged.Items)
                    {
                        item.Links = await glossaryLinkFactory.CreateEntryLinksAsync(item.Id);
                    }

                    paged.Links =
                    [
                        .. await paginationLinkFactory.CreatePaginationLinksAsync(
                            nameof(ListGlossaryEntries), paged, request.ToQueryParameters),
                        .. await glossaryLinkFactory.CreateCollectionLinksAsync()
                    ];
                });
            })
            .WithName(nameof(ListGlossaryEntries))
            .WithTags("Glossary")
            .RequireAuthorization(AuthorizationPolicies.RequireTranslatorRole)
            .Produces<PaginationResponse<GlossaryEntryResponse>>(StatusCodes.Status200OK);
    }
}
