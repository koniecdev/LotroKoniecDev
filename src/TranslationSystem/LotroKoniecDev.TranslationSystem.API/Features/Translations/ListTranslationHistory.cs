using System.Globalization;
using System.Security.Claims;
using LotroKoniecDev.Hateoas.ContentNegotiation;
using LotroKoniecDev.SharedKernel.Messaging;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.API.Auth;
using LotroKoniecDev.TranslationSystem.API.Auth.Provisioning;
using LotroKoniecDev.TranslationSystem.API.Common;
using LotroKoniecDev.TranslationSystem.API.Extensions;
using LotroKoniecDev.TranslationSystem.API.Hateoas.PaginationLinkFactories;
using LotroKoniecDev.TranslationSystem.API.Hateoas.TranslationAggregateFactories;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslationAggregate;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.API.Features.Translations;

/// <summary>
/// Every proposal of one row, newest first (#50, spec 0014): who wrote which text, when, and what became of
/// it. Every signed-in translator reads the history of every row, a removed row and a row with nothing to
/// translate included. An older approved proposal carries the <c>approve</c> link, which is the restore.
/// </summary>
internal sealed class ListTranslationHistory : IEndpoint
{
    /// <summary><see cref="ListTranslationHistoryRequest"/> already holds the page limits.</summary>
    internal sealed record Query(TranslationId Id, int Page, int PageSize)
        : IQuery<Result<TranslationHistoryPage>>, IPaginationable;

    internal sealed class Handler : IQueryHandler<Query, Result<TranslationHistoryPage>>
    {
        private readonly IApplicationReadDbContext _readDbContext;

        public async ValueTask<Result<TranslationHistoryPage>> Handle(Query query, CancellationToken cancellationToken)
        {
            if (query.Id == TranslationId.Empty)
            {
                return Result.Failure<TranslationHistoryPage>(DomainErrors.TranslationEntity.NotFound(query.Id));
            }

            AskedRow? row = await _readDbContext.Translations
                .Where(translation => translation.Id == query.Id)
                .Select(translation => new AskedRow(
                    translation.Status,
                    translation.RemovedInVersion != null))
                .FirstOrDefaultAsync(cancellationToken);

            if (row is null)
            {
                return Result.Failure<TranslationHistoryPage>(DomainErrors.TranslationEntity.NotFound(query.Id));
            }

            IQueryable<TranslationProposalReadModel> proposals = _readDbContext.TranslationProposals
                .Where(proposal => proposal.TranslationId == query.Id);

            int totalCount = await proposals.CountAsync(cancellationToken);

            // The live flag comes from this same statement: an approval that lands between two reads would leave
            // the flag on the text it just replaced.
            List<TranslationHistoryEntryResponse> entries = await proposals
                .OrderByDescending(proposal => proposal.CreatedAt)
                .ThenByDescending(proposal => proposal.Id)
                .ApplyPagination(query.Page, query.PageSize)
                .Select(proposal => new TranslationHistoryEntryResponse(
                    TranslationHistoryEntryKinds.Proposal,
                    proposal.CreatedAt,
                    new TranslatorSummaryResponse(proposal.Author!.Id, proposal.Author.DisplayName))
                {
                    Proposal = new TranslationHistoryProposalResponse(
                        proposal.Id,
                        proposal.Text,
                        proposal.Origin,
                        proposal.CopiedFromProposalId,
                        (proposal.Origin == TranslationProposalOrigin.OlderVersionPutBack
                            || proposal.Origin == TranslationProposalOrigin.ApprovedAgain)
                        && proposal.CopiedFrom!.Origin != TranslationProposalOrigin.Backfill
                            ? proposal.CopiedFrom.CreatedAt
                            : null,
                        proposal.Outcome,
                        proposal.DecidedBy == null
                            ? null
                            : new TranslatorSummaryResponse(proposal.DecidedBy.Id, proposal.DecidedBy.DisplayName),
                        proposal.DecidedAt,
                        proposal.Translation!.LiveProposalId == proposal.Id)
                    {
                        RejectionReason = proposal.RejectionReason
                    }
                })
                .ToListAsync(cancellationToken);

            PaginationResponse<TranslationHistoryEntryResponse> page = new()
            {
                Items = entries,
                Page = query.Page,
                PageSize = query.PageSize,
                TotalCount = totalCount
            };

            return Result.Success(new TranslationHistoryPage(page, row.Status, row.IsRemoved));
        }

        public Handler(IApplicationReadDbContext readDbContext)
        {
            _readDbContext = readDbContext;
        }

        private sealed record AskedRow(TranslationStatus Status, bool IsRemoved);
    }

    public void MapEndpoint(IEndpointRouteBuilder endpointRouteBuilder)
    {
        endpointRouteBuilder.MapGet("/api/v1/translations/{id:guid}/history", async (
                Guid id,
                [AsParameters] ListTranslationHistoryRequest request,
                IQueryHandler<Query, Result<TranslationHistoryPage>> handler,
                ITranslationAggregateLinkFactory translationLinkFactory,
                IPaginationLinkFactory paginationLinkFactory,
                ITranslatorProvisioner translatorProvisioner,
                ClaimsPrincipal user,
                CancellationToken cancellationToken) =>
            {
                TranslationId translationId = TranslationId.FromValue(id);
                Result<TranslationHistoryPage> result = await handler.Handle(
                    new Query(translationId, request.Page, request.PageSize), cancellationToken);

                if (result.IsFailure)
                {
                    return Results.Problem(result.Error.ToProblemDetails());
                }

                TranslationHistoryPage history = result.Value;
                TranslationLinkCaller caller = await TranslationLinkCaller.FromAsync(user, translatorProvisioner, cancellationToken);

                return HateoasResults.Ok(history.Page, async paged =>
                {
                    foreach (TranslationHistoryEntryResponse entry in paged.Items)
                    {
                        if (entry.Proposal is { } proposal)
                        {
                            proposal.Links = await translationLinkFactory.CreateProposalLinksAsync(
                                translationId,
                                proposal.Outcome,
                                entry.Author.Id,
                                proposal.IsLive,
                                history.Status,
                                history.IsRemoved,
                                caller);
                        }
                    }

                    paged.Links = [.. await paginationLinkFactory.CreatePaginationLinksAsync(
                        nameof(ListTranslationHistory), paged, page => RouteValuesFor(id, request, page))];
                });
            })
            .WithName(nameof(ListTranslationHistory))
            .WithTags("Translations")
            .RequireAuthorization(AuthorizationPolicies.RequireTranslatorRole)
            .Produces<PaginationResponse<TranslationHistoryEntryResponse>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    /// <summary>The row's id is a part of the address, so every page link needs it beside the page's options.</summary>
    private static IEnumerable<KeyValuePair<string, string?>> RouteValuesFor(
        Guid id,
        ListTranslationHistoryRequest request,
        int page) =>
        request.ToQueryParameters(page)
            .Prepend(new KeyValuePair<string, string?>(nameof(id), id.ToString("D", CultureInfo.InvariantCulture)));
}
