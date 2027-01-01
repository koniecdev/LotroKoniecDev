using System.Security.Claims;
using LotroKoniecDev.Hateoas.ContentNegotiation;
using LotroKoniecDev.SharedKernel.Messaging;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.API.Auth;
using LotroKoniecDev.TranslationSystem.API.Auth.Provisioning;
using LotroKoniecDev.TranslationSystem.API.Common;
using LotroKoniecDev.TranslationSystem.API.Extensions;
using LotroKoniecDev.TranslationSystem.API.Hateoas.CatalogEntryAggregateFactories;
using LotroKoniecDev.TranslationSystem.API.Hateoas.TranslationAggregateFactories;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;

namespace LotroKoniecDev.TranslationSystem.API.Features.Translations;

/// <summary>
/// The handler also reports the state the links need (removed), so the Contracts DTO stays free of it.
/// </summary>
internal sealed class GetTranslation : IEndpoint
{
    internal sealed record Query(TranslationId Id) : IQuery<Result<TranslationDetailRow>>;

    internal sealed class Handler : IQueryHandler<Query, Result<TranslationDetailRow>>
    {
        private readonly IApplicationReadDbContext _readDbContext;

        public Handler(IApplicationReadDbContext readDbContext)
        {
            _readDbContext = readDbContext;
        }

        public async ValueTask<Result<TranslationDetailRow>> Handle(Query query, CancellationToken cancellationToken)
        {
            if (query.Id == TranslationId.Empty)
            {
                return Result.Failure<TranslationDetailRow>(DomainErrors.TranslationEntity.NotFound(query.Id));
            }

            TranslationDetailRow? row = await TranslationDetailReader.ReadAsync(_readDbContext, query.Id, cancellationToken);

            return row is null
                ? Result.Failure<TranslationDetailRow>(DomainErrors.TranslationEntity.NotFound(query.Id))
                : Result.Success(row);
        }
    }

    public void MapEndpoint(IEndpointRouteBuilder endpointRouteBuilder)
    {
        endpointRouteBuilder.MapGet("/api/v1/translations/{id:guid}", async (
                Guid id,
                IQueryHandler<Query, Result<TranslationDetailRow>> handler,
                ITranslationAggregateLinkFactory translationLinkFactory,
                ICatalogEntryAggregateLinkFactory catalogEntryLinkFactory,
                ITranslatorProvisioner translatorProvisioner,
                ClaimsPrincipal user,
                CancellationToken cancellationToken) =>
            {
                Result<TranslationDetailRow> result = await handler.Handle(new Query(TranslationId.FromValue(id)), cancellationToken);

                if (result.IsFailure)
                {
                    return Results.Problem(result.Error.ToProblemDetails());
                }

                TranslationDetailRow row = result.Value;
                TranslationLinkCaller caller = await TranslationLinkCaller.FromAsync(user, translatorProvisioner, cancellationToken);

                return HateoasResults.Ok(row.ToResponse(), async response =>
                {
                    response.Links = await translationLinkFactory.CreateTranslationLinksAsync(
                        response.Id, response.Status, row.IsRemoved);

                    TranslationProposalResponse?[] proposals = [response.LiveProposal, response.WaitingProposal];
                    foreach (TranslationProposalResponse proposal in proposals.OfType<TranslationProposalResponse>())
                    {
                        proposal.Links = await translationLinkFactory.CreateProposalLinksAsync(
                            response.Id,
                            proposal.Outcome,
                            proposal.Author.Id,
                            isLive: proposal.Id == response.LiveProposal?.Id,
                            response.Status,
                            row.IsRemoved,
                            caller);
                    }

                    foreach (CatalogEntryMembershipResponse membership in response.Memberships)
                    {
                        membership.Links = await catalogEntryLinkFactory.CreateMembershipLinksAsync(
                            membership.Kind, membership.Did);
                    }
                });
            })
            .WithName(nameof(GetTranslation))
            .WithTags("Translations")
            .RequireAuthorization(AuthorizationPolicies.RequireTranslatorRole)
            .Produces<TranslationDetailResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }
}
