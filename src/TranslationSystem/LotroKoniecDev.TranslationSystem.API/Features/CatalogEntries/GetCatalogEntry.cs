using System.Linq.Expressions;
using System.Security.Claims;
using LotroKoniecDev.Hateoas.ContentNegotiation;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.SharedKernel.Messaging;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.TranslationSystem.API.Auth.CurrentUserAccessing;
using LotroKoniecDev.TranslationSystem.API.Common;
using LotroKoniecDev.TranslationSystem.API.Extensions;
using LotroKoniecDev.TranslationSystem.API.Features.Translations;
using LotroKoniecDev.TranslationSystem.API.Hateoas.CatalogEntryAggregateFactories;
using LotroKoniecDev.TranslationSystem.API.Hateoas.TranslationAggregateFactories;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslationAggregate;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;

/// <summary>
/// One catalog entry with its texts in order, each joined to its live translation row by the game's key
/// (spec 0008). The texts of its own file that it does not name come last (#1895). Anyone may read it, like the
/// translation list. A caller with no user gets no author (#1543).
/// </summary>
internal sealed class GetCatalogEntry : IEndpoint
{
    /// <summary>
    /// <see cref="Kind"/> is text from the address, never parsed into the domain's enum (ADR-0086 §7).
    /// <see cref="Caller"/> is the token's subject. Without one, the slots carry no author.
    /// </summary>
    internal sealed record Query(string Kind, int Did, ValueMaybe<IdentityId> Caller)
        : IQuery<Result<CatalogEntryDetailResponse>>;

    internal sealed class Handler : IQueryHandler<Query, Result<CatalogEntryDetailResponse>>
    {
        private readonly IApplicationReadDbContext _readDbContext;

        public async ValueTask<Result<CatalogEntryDetailResponse>> Handle(Query query, CancellationToken cancellationToken)
        {
            string kind = query.Kind.ToLowerInvariant();
            Expression<Func<TranslationReadModel, TranslationListRow>> toListRow = query.Caller.HasNoValue
                ? TranslationProjections.ToVisitorListRow
                : TranslationProjections.ToListRow;

            // The entry and its named texts are one statement, because the entry ids change on every import: with
            // two, an import in between gives an entry with no texts (ADR-0086 §3). The rows stay a list, although a
            // slot has one at most: with FirstOrDefault PostgreSQL numbers the whole Translations table first.
            EntryRow? entry = await _readDbContext.CatalogEntries
                .AsSingleQuery()
                .Where(catalogEntry => catalogEntry.Did == query.Did && catalogEntry.Kind.ToLower() == kind)
                .Select(catalogEntry => new EntryRow(
                    catalogEntry.Did,
                    catalogEntry.Kind,
                    catalogEntry.Name,
                    catalogEntry.Category,
                    catalogEntry.Level,
                    _readDbContext.CatalogTextSlots
                        .Where(slot => slot.EntryId == catalogEntry.Id)
                        .OrderBy(slot => slot.SortOrder)
                        .Select(slot => new SlotRow(
                            slot.SortOrder,
                            slot.Role,
                            slot.ObjectiveIndex,
                            slot.FileId,
                            slot.GossipId,
                            _readDbContext.Translations
                                .Where(translation => translation.FileId == slot.FileId
                                                      && translation.GossipId == slot.GossipId
                                                      && translation.RemovedInVersion == null)
                                .Select(toListRow)
                                .ToList()))
                        .ToList()))
                .FirstOrDefaultAsync(cancellationToken);

            if (entry is null)
            {
                return Result.Failure<CatalogEntryDetailResponse>(DomainErrors.CatalogEntry.NotFound(query.Kind, query.Did));
            }

            // A second statement, because in one the database would repeat every named text for every other text. It
            // looks up by kind and DID, never by the entry id, so an import in between cannot empty the group.
            List<TranslationListRow> others = await CatalogEntryTexts.OthersIn(_readDbContext)
                .Where(other => other.Entry.Did == entry.Did && other.Entry.Kind == entry.Kind)
                .OrderBy(other => other.Translation.GossipId)
                .Select(other => other.Translation)
                .Select(toListRow)
                .ToListAsync(cancellationToken);

            // When that import names fewer texts, a text of the first statement is also in the second.
            HashSet<(int FileId, long GossipId)> namedKeys = [.. entry.Slots.Select(slot => (slot.FileId, slot.GossipId))];
            others.RemoveAll(row => namedKeys.Contains((row.Item.FileId, row.Item.GossipId)));

            CatalogTextSlotResponse[] slots =
            [
                .. entry.Slots.Select(slot => slot.ToResponse()),
                .. others.Select((row, index) => new CatalogTextSlotResponse(
                    entry.Slots[^1].SortOrder + 1 + index,
                    CatalogEntryTexts.OtherRole,
                    ObjectiveIndex: null,
                    row.Item.FileId,
                    row.Item.GossipId,
                    row.ToResponse()))
            ];

            return Result.Success(new CatalogEntryDetailResponse(
                entry.Did,
                entry.Kind,
                entry.Name,
                entry.Category,
                entry.Level,
                CatalogEntryProgress.Of([.. slots.Select(slot => slot.Translation?.Status)]),
                slots));
        }

        public Handler(IApplicationReadDbContext readDbContext)
        {
            _readDbContext = readDbContext;
        }

        private sealed record EntryRow(
            int Did,
            string Kind,
            string Name,
            string? Category,
            int? Level,
            List<SlotRow> Slots);

        /// <param name="LiveRows">One row, or none when the slot has no live row: the key is unique.</param>
        private sealed record SlotRow(
            int SortOrder,
            string Role,
            int? ObjectiveIndex,
            int FileId,
            long GossipId,
            List<TranslationListRow> LiveRows)
        {
            public CatalogTextSlotResponse ToResponse() =>
                new(SortOrder, Role, ObjectiveIndex, FileId, GossipId, LiveRows.SingleOrDefault()?.ToResponse());
        }
    }

    public void MapEndpoint(IEndpointRouteBuilder endpointRouteBuilder)
    {
        endpointRouteBuilder.MapGet("/api/v1/catalog-entries/{kind}/{did:int}", async (
                string kind,
                int did,
                IQueryHandler<Query, Result<CatalogEntryDetailResponse>> handler,
                ICatalogEntryAggregateLinkFactory catalogEntryLinkFactory,
                ITranslationAggregateLinkFactory translationLinkFactory,
                ICurrentUserAccessor currentUserAccessor,
                ClaimsPrincipal user,
                CancellationToken cancellationToken) =>
            {
                Query query = new(kind, did, currentUserAccessor.MaybeIdentityId);

                Result<CatalogEntryDetailResponse> result = await handler.Handle(query, cancellationToken);

                if (result.IsFailure)
                {
                    return Results.Problem(result.Error.ToProblemDetails());
                }

                bool callerIsAdmin = user.IsInRole(AuthConstants.Roles.Admin);
                bool callerIsTranslator = callerIsAdmin || user.IsInRole(AuthConstants.Roles.Translator);

                return HateoasResults.Ok(result.Value, async entry =>
                {
                    foreach (TranslationListItemResponse item in
                             entry.Slots.Select(slot => slot.Translation).OfType<TranslationListItemResponse>())
                    {
                        await translationLinkFactory.AttachListItemLinksAsync(item, callerIsTranslator, callerIsAdmin);
                    }

                    entry.Links =
                    [
                        .. await catalogEntryLinkFactory.CreateCatalogEntryLinksAsync(entry.Kind, entry.Did),
                        .. await translationLinkFactory.CreateCollectionLinksAsync(callerIsAdmin)
                    ];
                });
            })
            .WithName(nameof(GetCatalogEntry))
            .WithTags("CatalogEntries")
            .AllowAnonymous()
            .Produces<CatalogEntryDetailResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }
}
