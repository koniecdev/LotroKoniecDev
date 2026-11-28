using LotroKoniecDev.Hateoas.ContentNegotiation;
using LotroKoniecDev.SharedKernel.Messaging;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.API.Auth;
using LotroKoniecDev.TranslationSystem.API.Common;
using LotroKoniecDev.TranslationSystem.API.Extensions;
using LotroKoniecDev.TranslationSystem.API.Hateoas.TranslationAggregateFactories;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Services;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslationAggregate;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.API.Features.Translations;

/// <summary>
/// The editor's "other rows with the same text" panel (#1347): live rows whose English is exactly the
/// asked row's, so a translator sees how the same words were already translated. Text only, not the args
/// columns: a shown match needs no argument identity. The count of empty rows for the copy into identical
/// rows matches the args too (#1587), and the copy's link comes with it (ADR-0040 amendment).
/// </summary>
internal sealed class ListSameSourceTextTranslations : IEndpoint
{
    /// <summary>The list's default page size. An empty or one-word English text can have thousands of twins.</summary>
    internal const int MaxItems = 50;

    /// <summary>
    /// <see cref="AskedIsOutOfStep"/>: the previous app revision wrote the asked row, so it takes no copy
    /// until #1388 (spec 0014, "The deploy window"); the link factory reads it.
    /// </summary>
    internal sealed record QueryResult(SameSourceTextTranslationsResponse Response, bool AskedIsOutOfStep);

    internal sealed record Query(TranslationId Id) : IQuery<Result<QueryResult>>;

    internal sealed class Handler : IQueryHandler<Query, Result<QueryResult>>
    {
        private readonly IApplicationReadDbContext _readDbContext;

        public async ValueTask<Result<QueryResult>> Handle(
            Query query,
            CancellationToken cancellationToken)
        {
            if (query.Id == TranslationId.Empty)
            {
                return Result.Failure<QueryResult>(DomainErrors.TranslationEntity.NotFound(query.Id));
            }

            // A removed row is out of translation work, and it never carries the rel to this endpoint.
            AskedSource? asked = await _readDbContext.Translations
                .Where(translation => translation.Id == query.Id && translation.RemovedInVersion == null)
                .Select(translation => new AskedSource(
                    translation.SourceText,
                    translation.ArgsOrder,
                    translation.ArgsId,
                    translation.TranslatedText != null,
                    translation.ProposalStampAt,
                    translation.UpdatedAt))
                .FirstOrDefaultAsync(cancellationToken);

            if (asked is null)
            {
                return Result.Failure<QueryResult>(DomainErrors.TranslationEntity.NotFound(query.Id));
            }

            string sourceText = asked.SourceText;
            string? argsOrder = asked.ArgsOrder;
            string? argsId = asked.ArgsId;

            IQueryable<TranslationReadModel> liveGroup = _readDbContext.Translations
                .Where(translation => translation.RemovedInVersion == null && translation.SourceText == sourceText);

            List<SameSourceTextItemResponse> items = await liveGroup
                .Where(translation => translation.Id != query.Id)
                .OrderBy(translation => translation.TranslatedText == null)
                .ThenBy(translation => translation.FileId)
                .ThenBy(translation => translation.GossipId)
                .Take(MaxItems)
                .Select(TranslationProjections.ToSameSourceTextItem)
                .ToListAsync(cancellationToken);

            // One statement for every number. The explicit null check keeps an untranslated twin from
            // counting as a different Polish text: LINQ counts null as a value, SQL does not. C# == on the
            // nullable args is null-safe in EF Core.
            GroupSummary? summary = await liveGroup
                .GroupBy(translation => translation.SourceText)
                .Select(group => new GroupSummary(
                    group.Count(translation => translation.Id != query.Id),
                    group
                        .Where(translation => translation.TranslatedText != null)
                        .Select(translation => translation.TranslatedText)
                        .Distinct()
                        .Count(),
                    group.Count(translation => translation.Id != query.Id
                        && translation.TranslatedText == null
                        && (translation.ProposalStampAt == null || translation.ProposalStampAt == translation.UpdatedAt)
                        && translation.ArgsOrder == argsOrder
                        && translation.ArgsId == argsId)))
                .FirstOrDefaultAsync(cancellationToken);

            SameSourceTextTranslationsResponse response = new(
                items,
                summary?.OtherRows ?? 0,
                summary?.DistinctTranslations > 1,
                summary?.EmptyIdenticalRows ?? 0);

            return Result.Success(new QueryResult(
                response,
                ProposalStamp.IsOutOfStep(asked.ProposalStampAt, asked.UpdatedAt, asked.HasTranslatedText)));
        }

        public Handler(IApplicationReadDbContext readDbContext)
        {
            _readDbContext = readDbContext;
        }

        private sealed record AskedSource(
            string SourceText,
            string? ArgsOrder,
            string? ArgsId,
            bool HasTranslatedText,
            DateTimeOffset? ProposalStampAt,
            DateTimeOffset UpdatedAt);

        private sealed record GroupSummary(int OtherRows, int DistinctTranslations, int EmptyIdenticalRows);
    }

    public void MapEndpoint(IEndpointRouteBuilder endpointRouteBuilder)
    {
        endpointRouteBuilder.MapGet("/api/v1/translations/{id:guid}/same-source-text", async (
                Guid id,
                IQueryHandler<Query, Result<QueryResult>> handler,
                ITranslationAggregateLinkFactory translationLinkFactory,
                CancellationToken cancellationToken) =>
            {
                TranslationId translationId = TranslationId.FromValue(id);
                Result<QueryResult> result = await handler.Handle(new Query(translationId), cancellationToken);

                // A removed row is a 404 above, so every answer here is about a live row.
                return result.IsSuccess
                    ? HateoasResults.Ok(result.Value.Response, async response =>
                        response.Links = await translationLinkFactory.CreateSameSourceTextLinksAsync(
                            translationId, response.EmptyIdenticalCount, result.Value.AskedIsOutOfStep))
                    : Results.Problem(result.Error.ToProblemDetails());
            })
            .WithName(nameof(ListSameSourceTextTranslations))
            .WithTags("Translations")
            .RequireAuthorization(AuthorizationPolicies.RequireTranslatorRole)
            .Produces<SameSourceTextTranslationsResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }
}
