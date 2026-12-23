using FluentValidation;
using FluentValidation.Results;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.Messaging;
using LotroKoniecDev.Application.Extensions;
using LotroKoniecDev.Domain.Core.Errors;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.Application.Features.TranslationFileSyncing;

internal sealed partial class SyncTranslationFileCommandHandler
    : ICommandHandler<SyncTranslationFileCommand, Result<TranslationFileSyncResponse>>
{
    private readonly ITranslationFileEndpointResolver _endpointResolver;
    private readonly ITranslationFileDownloader _downloader;
    private readonly ITranslationFileCache _cache;
    private readonly IValidator<SyncTranslationFileCommand> _validator;
    private readonly ILogger<SyncTranslationFileCommandHandler> _logger;

    public SyncTranslationFileCommandHandler(
        ITranslationFileEndpointResolver endpointResolver,
        ITranslationFileDownloader downloader,
        ITranslationFileCache cache,
        IValidator<SyncTranslationFileCommand> validator,
        ILogger<SyncTranslationFileCommandHandler> logger)
    {
        _endpointResolver = endpointResolver;
        _downloader = downloader;
        _cache = cache;
        _validator = validator;
        _logger = logger;
    }

    public async ValueTask<Result<TranslationFileSyncResponse>> Handle(
        SyncTranslationFileCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        ValidationResult validationResult = _validator.Validate(command);
        if (!validationResult.IsValid)
        {
            return Result.Failure<TranslationFileSyncResponse>(
                validationResult.ToValidationError(nameof(SyncTranslationFileCommand)));
        }

        string? cachedEndpointHref = _cache.ReadEndpointHref(command.TranslationFilePath);

        // Every entry point comes from the service document, by rel (ADR-0041, #611). A failed lookup
        // is treated like an unreachable server: reported, and the launch goes on, because a server that
        // is down must not stop it (spec 0001 Q5) and nothing here may guess a path.
        Result<Uri> endpointResult =
            await _endpointResolver.ResolveAsync(command.TmsBaseUrl, cachedEndpointHref, cancellationToken);

        if (endpointResult.IsFailure)
        {
            return Result.Success(new TranslationFileSyncResponse(
                TranslationFileSyncOutcome.EndpointUnresolvedUsedCache, endpointResult.Error.Message));
        }

        Uri endpoint = endpointResult.Value;
        string? currentETag = _cache.ReadETag(command.TranslationFilePath);

        Result<TranslationFileFetchResult> fetchResult =
            await _downloader.FetchAsync(endpoint, currentETag, cancellationToken);

        if (fetchResult.IsFailure)
        {
            // A failed fetch never stops the launch (spec 0001 Q5): it falls back to the local file, and
            // the launch path reports it when it is missing. A file the client refused gets its own
            // outcome, so the report does not say that the server was down (#391, #1381).
            TranslationFileSyncOutcome outcome = fetchResult.Error.Code switch
            {
                DomainErrors.TranslationFileSync.IntegrityCheckFailedCode => TranslationFileSyncOutcome.IntegrityCheckFailedUsedCache,
                DomainErrors.TranslationFileSync.ResponseTooLargeCode => TranslationFileSyncOutcome.ResponseTooLargeUsedCache,
                _ => TranslationFileSyncOutcome.OfflineUsedCache
            };

            if (outcome is TranslationFileSyncOutcome.ResponseTooLargeUsedCache)
            {
                LogFileOverSizeLimit(_logger, fetchResult.Error.Message);
            }

            return Result.Success(new TranslationFileSyncResponse(outcome, fetchResult.Error.Message));
        }

        RememberEndpoint(command.TranslationFilePath, endpoint, cachedEndpointHref);

        TranslationFileFetchResult fetch = fetchResult.Value;
        if (!fetch.IsModified)
        {
            return Result.Success(new TranslationFileSyncResponse(TranslationFileSyncOutcome.UpToDate, null));
        }

        Result save = _cache.Save(command.TranslationFilePath, fetch.Content!, fetch.ETag!);
        if (save.IsFailure)
        {
            return Result.Failure<TranslationFileSyncResponse>(save.Error);
        }

        return Result.Success(new TranslationFileSyncResponse(TranslationFileSyncOutcome.Updated, null));
    }

    /// <summary>
    /// Stores the endpoint that just served the file. It writes only when the value changed, so the
    /// normal case, an unchanged href answering 304, touches no disk.
    /// <para>
    /// A failed write is only logged: the file is a hint for a future outage, and the next run
    /// resolves the endpoint again. Failing the sync would make the launch depend on a writable cache
    /// folder, which is as bad as depending on the network (spec 0001 Q5). A failed
    /// <see cref="ITranslationFileCache.Save"/> is still fatal: there we lost the downloaded file.
    /// </para>
    /// </summary>
    private void RememberEndpoint(string translationFilePath, Uri endpoint, string? cachedEndpointHref)
    {
        string href = endpoint.ToString();
        if (string.Equals(href, cachedEndpointHref, StringComparison.Ordinal))
        {
            return;
        }

        Result save = _cache.SaveEndpointHref(translationFilePath, href);
        if (save.IsFailure)
        {
            LogEndpointHintNotPersisted(_logger, href, save.Error.Message);
        }
    }

    [LoggerMessage(
        EventId = EventIds.TranslationFileEndpointHintNotPersisted,
        Level = LogLevel.Warning,
        Message = "Could not persist the translation-file endpoint hint {Endpoint} ({Error}); "
                  + "the sync continues and re-resolves it from discovery next run")]
    private static partial void LogEndpointHintNotPersisted(ILogger logger, string endpoint, string error);

    [LoggerMessage(
        EventId = EventIds.TranslationFileOverSizeLimit,
        Level = LogLevel.Warning,
        Message = "The translation file on the server is over this version's size limit ({Error}); "
                  + "the sync keeps the earlier file, and no retry can help")]
    private static partial void LogFileOverSizeLimit(ILogger logger, string error);
}
