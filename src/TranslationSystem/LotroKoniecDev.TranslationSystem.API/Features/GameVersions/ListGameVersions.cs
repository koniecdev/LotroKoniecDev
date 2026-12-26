using System.Globalization;
using System.Linq.Expressions;
using System.Security.Claims;
using LotroKoniecDev.Hateoas.ContentNegotiation;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.SharedKernel.Messaging;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.API.Auth;
using LotroKoniecDev.TranslationSystem.API.Common;
using LotroKoniecDev.TranslationSystem.API.Extensions;
using LotroKoniecDev.TranslationSystem.API.Hateoas.GameVersionAggregateFactories;
using LotroKoniecDev.TranslationSystem.API.QueriesSorting;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.GameVersions;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.GameVersionAggregate;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.API.Features.GameVersions;

/// <summary>
/// Newest first, by version number (spec 0001, ADR-0089). One row per game update, so it is not paged.
/// </summary>
internal sealed class ListGameVersions : IEndpoint
{
    internal sealed record Query(string? Sort = null) : IQuery<Result<IReadOnlyList<GameVersionResponse>>>, ISortable;

    internal sealed class Handler : IQueryHandler<Query, Result<IReadOnlyList<GameVersionResponse>>>
    {
        private readonly IApplicationReadDbContext _readDbContext;

        public Handler(IApplicationReadDbContext readDbContext)
        {
            _readDbContext = readDbContext;
        }

        public async ValueTask<Result<IReadOnlyList<GameVersionResponse>>> Handle(Query query, CancellationToken cancellationToken)
        {
            bool usesDefaultOrder = !SortParser.Parse(query.Sort).Any();

            IQueryable<GameVersionReadModel> gameVersions = usesDefaultOrder
                ? _readDbContext.GameVersions
                : _readDbContext.GameVersions.ApplyMultipleSorting(
                    query.Sort!,
                    GetSortProperty,
                    gameVersion => gameVersion.Id)
                : _readDbContext.GameVersions.OrderByDescending(gameVersion => gameVersion.DetectedAt);

            List<GameVersionResponse> items = await gameVersions
                .Select(gameVersion => new GameVersionResponse(
                    gameVersion.Id,
                    gameVersion.LotroNotationVersion,
                    gameVersion.DetectedAt,
                    gameVersion.Status))
                .ToListAsync(cancellationToken);

            if (usesDefaultOrder)
            {
                // In memory, because the column is text and SQL would put 48.10 before 48.9.
                items = [.. items.OrderByDescending(item => LotroNotationVersion.Create(item.Version).Value)];
            }

            return Result.Success<IReadOnlyList<GameVersionResponse>>(items);
        }

        /// <summary>
        /// An unknown key falls back to <c>DetectedAt</c>, ascending unless it asks for <c>:desc</c>: oldest
        /// first, unlike the default with no <c>sort</c>. <c>version</c> sorts alphabetically, not by version number.
        /// <c>status</c> sorts by the enum's name, because the column stores it.
        /// </summary>
        private static Expression<Func<GameVersionReadModel, object>> GetSortProperty(string propertyName)
            => propertyName.ToLower(CultureInfo.InvariantCulture) switch
            {
                "version" => gameVersion => gameVersion.LotroNotationVersion,
                "detectedat" => gameVersion => gameVersion.DetectedAt,
                "status" => gameVersion => gameVersion.Status,
                _ => gameVersion => gameVersion.DetectedAt
            };
    }

    public void MapEndpoint(IEndpointRouteBuilder endpointRouteBuilder)
    {
        endpointRouteBuilder.MapGet("/api/v1/game-versions", async (
                [AsParameters] ListGameVersionsRequest request,
                IQueryHandler<Query, Result<IReadOnlyList<GameVersionResponse>>> handler,
                IGameVersionAggregateLinkFactory gameVersionLinkFactory,
                ClaimsPrincipal user,
                CancellationToken cancellationToken) =>
            {
                Result<IReadOnlyList<GameVersionResponse>> result =
                    await handler.Handle(new Query(request.Sort), cancellationToken);

                if (result.IsFailure)
                {
                    return Results.Problem(result.Error.ToProblemDetails());
                }

                CollectionResponse<GameVersionResponse> response = new() { Items = result.Value };
                bool callerIsAdmin = user.IsInRole(AuthConstants.Roles.Admin);

                return HateoasResults.Ok(response, async collection =>
                {
                    foreach (GameVersionResponse item in collection.Items)
                    {
                        item.Links = await gameVersionLinkFactory.CreateGameVersionLinksAsync(
                            item.Id, item.Status, callerIsAdmin);
                    }

                    collection.Links = await gameVersionLinkFactory.CreateCollectionLinksAsync(callerIsAdmin);
                });
            })
            .WithName(nameof(ListGameVersions))
            .WithTags("GameVersions")
            .RequireAuthorization(AuthorizationPolicies.RequireTranslatorRole)
            .Produces<CollectionResponse<GameVersionResponse>>(StatusCodes.Status200OK);
    }
}
