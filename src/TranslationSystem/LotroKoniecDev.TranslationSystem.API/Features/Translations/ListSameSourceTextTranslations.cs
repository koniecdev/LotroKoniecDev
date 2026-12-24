using LotroKoniecDev.Hateoas.ContentNegotiation;
using LotroKoniecDev.SharedKernel.Messaging;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.API.Auth;
using LotroKoniecDev.TranslationSystem.API.Common;
using LotroKoniecDev.TranslationSystem.API.Extensions;
using LotroKoniecDev.TranslationSystem.API.Hateoas.TranslationAggregateFactories;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslationAggregate;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.API.Features.Translations;

/// <summary>
/// The editor's "other rows with the same text" panel (#1347): live rows whose English is exactly the
/// asked row's, so a translator sees how the same words were already translated. The rows with nothing to
/// translate are left out (#1421). Text only, not the args columns: a shown match needs no argument
/// identity. The count of rows the copy into identical rows can fill matches the args too (#1587), and the
/// copy's link comes with it (ADR-0040 amendment). It takes every draft, also one that already holds this
/// row's text: the panel cannot know what will be typed (#1648).
/// </summary>
internal sealed class ListSameSourceTextTranslations : IEndpoint
{
    /// <summary>The list's default page size. An empty or one-word English text can have thousands of twins.</summary>
    internal const int MaxItems = 50;

    internal sealed record Query(TranslationId Id) : IQuery<Result<SameSourceTextTranslationsResponse>>;

    internal sealed class Handler : IQueryHandler<Query, Result<SameSourceTextTranslationsResponse>>
    {
        private readonly IApplicationReadDbContext _readDbContext;

        public async ValueTask<Result<SameSourceTextTranslationsResponse>> Handle(
            Query query,
            CancellationToken cancellationToken)
        {
            if (query.Id == TranslationId.Empty)
            {
                return Result.Failure<SameSourceTextTranslationsResponse>(DomainErrors.TranslationEntity.NotFound(query.Id));
            }

            // A removed row and a row with nothing to translate are out of translation work, and neither ever
            // carries the rel to this endpoint.
            AskedSource? asked = await _readDbContext.Translations
                .Where(translation => translation.Id == query.Id
                                      && translation.RemovedInVersion == null
                                      && translation.Status != TranslationStatus.NothingToTranslate)
                .Select(translation => new AskedSource(
                    translation.SourceText,
                    translation.ArgsOrder,
                    translation.ArgsId))
                .FirstOrDefaultAsync(cancellationToken);

            if (asked is null)
            {
                return Result.Failure<SameSourceTextTranslationsResponse>(DomainErrors.TranslationEntity.NotFound(query.Id));
            }

            string sourceText = asked.SourceText;
            string? argsOrder = asked.ArgsOrder;
            string? argsId = asked.ArgsId;

            IQueryable<TranslationReadModel> liveGroup = _readDbContext.Translations
                .Where(translation => translation.RemovedInVersion == null
                                      && translation.Status != TranslationStatus.NothingToTranslate
                                      && translation.SourceText == sourceText);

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
                        && (translation.Status == TranslationStatus.Untranslated
                            || translation.Status == TranslationStatus.Draft)
                        && translation.ArgsOrder == argsOrder
                        && translation.ArgsId == argsId)))
                .FirstOrDefaultAsync(cancellationToken);

            SameSourceTextTranslationsResponse response = new(
                items,
                summary?.OtherRows ?? 0,
                summary?.DistinctTranslations > 1,
                summary?.FillableIdenticalRows ?? 0);

            return Result.Success(response);
        }

        public Handler(IApplicationReadDbContext readDbContext)
        {
            _readDbContext = readDbContext;
        }

        private sealed record AskedSource(string SourceText, string? ArgsOrder, string? ArgsId);

        private sealed record GroupSummary(int OtherRows, int DistinctTranslations, int FillableIdenticalRows);
    }

    public void MapEndpoint(IEndpointRouteBuilder endpointRouteBuilder)
    {
        endpointRouteBuilder.MapGet("/api/v1/translations/{id:guid}/same-source-text", async (
                Guid id,
                IQueryHandler<Query, Result<SameSourceTextTranslationsResponse>> handler,
                ITranslationAggregateLinkFactory translationLinkFactory,
                CancellationToken cancellationToken) =>
            {
                TranslationId translationId = TranslationId.FromValue(id);
                Result<SameSourceTextTranslationsResponse> result = await handler.Handle(new Query(translationId), cancellationToken);

                // A removed row and a row with nothing to translate are a 404 above, so every answer here is
                // about a live row still in translation work.
                return result.IsSuccess
                    ? HateoasResults.Ok(result.Value, async response =>
                        response.Links = await translationLinkFactory.CreateSameSourceTextLinksAsync(
                            translationId, response.FillableIdenticalCount))
                    : Results.Problem(result.Error.ToProblemDetails());
            })
            .WithName(nameof(ListSameSourceTextTranslations))
            .WithTags("Translations")
            .RequireAuthorization(AuthorizationPolicies.RequireTranslatorRole)
            .Produces<SameSourceTextTranslationsResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }
}
