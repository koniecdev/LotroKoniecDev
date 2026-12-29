using LotroKoniecDev.SharedKernel.Messaging;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.API.Common;
using LotroKoniecDev.TranslationSystem.API.Extensions;
using LotroKoniecDev.TranslationSystem.Contracts.Progress;

namespace LotroKoniecDev.TranslationSystem.API.Features.Progress;

/// <summary>
/// The public landing-page numbers (#309): the grouping of <see cref="Translations.GetTranslationStats"/>
/// plus the processed game version with the highest number (ADR-0089). A separate anonymous endpoint, not
/// the dashboard one opened up, so the public contract stays fixed and only totals are exposed. The answer
/// comes from <see cref="PublicProgressSnapshot"/>, so a visitor sends no query to the database, except right
/// after a start, before the first count (#1954). The HTTP <c>no-store</c> header still applies.
/// </summary>
internal sealed class GetPublicProgress : IEndpoint
{
    internal sealed record Query : IQuery<Result<PublicProgressResponse>>;

    internal sealed class Handler : IQueryHandler<Query, Result<PublicProgressResponse>>
    {
        private readonly PublicProgressSnapshot _snapshot;

        public async ValueTask<Result<PublicProgressResponse>> Handle(Query query, CancellationToken cancellationToken) =>
            Result.Success(await _snapshot.GetAsync(cancellationToken));

        public Handler(PublicProgressSnapshot snapshot)
        {
            _snapshot = snapshot;
        }
    }

    public void MapEndpoint(IEndpointRouteBuilder endpointRouteBuilder)
    {
        endpointRouteBuilder.MapGet("/api/v1/progress", async (
                IQueryHandler<Query, Result<PublicProgressResponse>> handler,
                CancellationToken cancellationToken) =>
            {
                Result<PublicProgressResponse> result = await handler.Handle(new Query(), cancellationToken);

                return result.IsSuccess
                    ? Results.Ok(result.Value)
                    : Results.Problem(result.Error.ToProblemDetails());
            })
            .WithName(nameof(GetPublicProgress))
            .WithTags("Progress")
            .AllowAnonymous()
            .Produces<PublicProgressResponse>(StatusCodes.Status200OK);
    }
}
