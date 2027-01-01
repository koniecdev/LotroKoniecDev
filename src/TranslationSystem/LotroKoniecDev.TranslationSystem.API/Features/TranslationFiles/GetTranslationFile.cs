using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Enums;
using LotroKoniecDev.SharedKernel.Messaging;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.API.Common;
using LotroKoniecDev.TranslationSystem.API.Extensions;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;

namespace LotroKoniecDev.TranslationSystem.API.Features.TranslationFiles;

/// <summary>
/// Serves the pre-built translation file (spec 0001), open to anyone because the CLI downloads it. The
/// background rebuild runs after a short delay (PERF-04, ADR-0021), so a download can lag a commit.
/// The 304 decision needs only the hash, which is held in memory (#1941), and a full body streams from the
/// disk copy (PERF-09, ADR-0064). The ETag is also the integrity hash the patcher checks (AUDIT-SEC-01):
/// change the hash algorithm or the strong-ETag format only together with the patcher.
/// </summary>
internal sealed class GetTranslationFile : IEndpoint
{
    /// <summary>
    /// The download's own limiter policy, registered in Program.cs. It replaces fixed-by-ip on this
    /// route (ADR-0064, 2026-11-14 amendment).
    /// </summary>
    internal const string RateLimitPolicy = "translation-file-download";

    private const string SupportedLanguage = SupportedLanguages.Polish;

    /// <summary>
    /// The CLI decodes the body by this charset.
    /// </summary>
    private const string TextPlainUtf8 = "text/plain; charset=utf-8";

    internal sealed record HashQuery(string Lang) : IQuery<Result<string>>;

    internal sealed record Query(string Lang, string ContentHash) : IQuery<Result<TranslationFileResult>>;

    internal sealed record TranslationFileResult(Stream Content, string ETag);

    internal sealed class HashHandler : IQueryHandler<HashQuery, Result<string>>
    {
        private readonly CurrentTranslationFileHash _currentHash;
        private readonly IApplicationReadDbContext _readDbContext;

        public HashHandler(CurrentTranslationFileHash currentHash, IApplicationReadDbContext readDbContext)
        {
            _currentHash = currentHash;
            _readDbContext = readDbContext;
        }

        public async ValueTask<Result<string>> Handle(HashQuery query, CancellationToken cancellationToken)
        {
            if (ValidateLanguage(query.Lang) is { } validationError)
            {
                return Result.Failure<string>(validationError);
            }

            if (_currentHash.Find(SupportedLanguage) is { } heldHash)
            {
                return Result.Success(heldHash);
            }

            string? storedHash = await _readDbContext.PrecomputedTranslationFiles
                .Where(file => file.Language == SupportedLanguage)
                .Select(file => file.ContentHash)
                .FirstOrDefaultAsync(cancellationToken);

            return storedHash is null
                ? Result.Failure<string>(NotFound())
                : Result.Success(_currentHash.HoldIfNone(SupportedLanguage, storedHash));
        }
    }

    internal sealed class Handler : IQueryHandler<Query, Result<TranslationFileResult>>
    {
        private readonly CurrentTranslationFileHash _currentHash;
        private readonly ITranslationFileDiskCache _diskCache;

        public Handler(CurrentTranslationFileHash currentHash, ITranslationFileDiskCache diskCache)
        {
            _currentHash = currentHash;
            _diskCache = diskCache;
        }

        public async ValueTask<Result<TranslationFileResult>> Handle(Query query, CancellationToken cancellationToken)
        {
            if (ValidateLanguage(query.Lang) is { } validationError)
            {
                return Result.Failure<TranslationFileResult>(validationError);
            }

            TranslationFileCopy? copy = await _diskCache.OpenAsync(SupportedLanguage, query.ContentHash, cancellationToken);

            if (copy is null)
            {
                return Result.Failure<TranslationFileResult>(NotFound());
            }

            // The copy can be newer than the held hash. Keeping the old hash would send the whole file again on
            // every click of a player who already has the newer one.
            _currentHash.ReplaceIfStillHeld(SupportedLanguage, query.ContentHash, copy.ContentHash);

            return Result.Success(new TranslationFileResult(copy.Content, copy.ContentHash));
        }
    }

    public void MapEndpoint(IEndpointRouteBuilder endpointRouteBuilder)
    {
        endpointRouteBuilder.MapGet("/api/v1/translation-files/{lang}", async (
                string lang,
                IQueryHandler<HashQuery, Result<string>> hashHandler,
                IQueryHandler<Query, Result<TranslationFileResult>> handler,
                TranslationFileDownloadMetrics metrics,
                HttpContext httpContext,
                CancellationToken cancellationToken) =>
            {
                Result<string> hashResult = await hashHandler.Handle(new HashQuery(lang), cancellationToken);

                if (hashResult.IsFailure)
                {
                    return Results.Problem(hashResult.Error.ToProblemDetails());
                }

                EntityTagHeaderValue entityTag = new($"\"{hashResult.Value}\"");

                // If-None-Match is a list and may be "*" (RFC 9110 §13.1.2).
                bool notModified = httpContext.Request.GetTypedHeaders().IfNoneMatch
                    .Any(candidate => candidate.Equals(EntityTagHeaderValue.Any)
                                      || candidate.Compare(entityTag, useStrongComparison: true));

                if (notModified)
                {
                    SetRevalidationHeaders(httpContext, entityTag);
                    return Results.StatusCode(StatusCodes.Status304NotModified);
                }

                Result<TranslationFileResult> result = await handler.Handle(
                    new Query(lang, hashResult.Value), cancellationToken);

                if (result.IsFailure)
                {
                    return Results.Problem(result.Error.ToProblemDetails());
                }

                // The tag of the copy actually sent, which is newer if a rebuild landed in between.
                SetRevalidationHeaders(httpContext, new EntityTagHeaderValue($"\"{result.Value.ETag}\""));
                metrics.RecordFullDownload(result.Value.Content.Length);
                return Results.Stream(result.Value.Content, TextPlainUtf8);
            })
            .WithName(nameof(GetTranslationFile))
            .WithTags("TranslationFiles")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicy)
            .Produces<string>(StatusCodes.Status200OK, "text/plain")
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
    }

    /// <summary>
    /// Clients keep the file they have and ask again with <c>If-None-Match</c>. Setting Cache-Control
    /// here stops GlobalNoCacheMiddleware from adding no-store.
    /// </summary>
    private static void SetRevalidationHeaders(HttpContext httpContext, EntityTagHeaderValue entityTag)
    {
        httpContext.Response.Headers.CacheControl = "private, no-cache";
        httpContext.Response.GetTypedHeaders().ETag = entityTag;
    }

    private static Error? ValidateLanguage(string lang)
        => string.Equals(lang, SupportedLanguage, StringComparison.OrdinalIgnoreCase)
            ? null
            : new Error(
                "TranslationFiles.UnsupportedLanguage",
                $"Language '{lang}' is not supported; only '{SupportedLanguage}' exists today.",
                TypeOfError.Validation);

    private static Error NotFound()
        => new(
            "TranslationFiles.NotFound",
            $"No translation file has been built for '{SupportedLanguage}' yet.",
            TypeOfError.NotFound);
}
