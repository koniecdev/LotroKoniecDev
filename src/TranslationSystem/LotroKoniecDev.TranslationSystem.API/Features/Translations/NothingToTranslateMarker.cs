using LotroKoniecDev.TranslationSystem.API.Features.Import;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Repositories;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.Abstractions;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace LotroKoniecDev.TranslationSystem.API.Features.Translations;

/// <summary>
/// Gives <see cref="TranslationStatus.NothingToTranslate"/> to the rows that no import judges again: the ones
/// stored before #1421, or reset by its rollback statement (#1822). A person starts it with
/// <see cref="StartArguments.MarkNothingToTranslateWord"/>, never a deploy (ADR-0023, amendment of 2026-12-26).
/// </summary>
internal sealed partial class NothingToTranslateMarker
{
    private readonly ITranslationRepository _translationRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IApplicationReadDbContext _readDbContext;
    private readonly TimeProvider _timeProvider;
    private readonly ImportSettings _settings;
    private readonly ILogger<NothingToTranslateMarker> _logger;

    /// <summary>
    /// Every page commits on its own, so a run that stops leaves the earlier pages done and the next run takes
    /// the rest. A row to mark that somebody else changed after its page was read ends the run with a
    /// concurrency error, and that person's write stays.
    /// </summary>
    public async Task<NothingToTranslateMarking> MarkAsync(CancellationToken cancellationToken)
    {
        int checkedRows = 0;
        int changedRows = 0;
        FragmentKey? lastKey = null;

        while (true)
        {
            IReadOnlyList<Translation> page = await _translationRepository.GetUntranslatedPageAsync(
                lastKey, _settings.ApplyChunkSize, cancellationToken);
            if (page.Count == 0)
            {
                break;
            }

            changedRows += await MarkPageAsync(page, cancellationToken);
            checkedRows += page.Count;
            lastKey = page[^1].FragmentKey;
            _unitOfWork.ClearChangeTracker();

            LogPageDone(_logger, checkedRows, changedRows);
        }

        LogStepDone(_logger, checkedRows, changedRows);
        return new NothingToTranslateMarking(checkedRows, changedRows);
    }

    public NothingToTranslateMarker(
        ITranslationRepository translationRepository,
        IUnitOfWork unitOfWork,
        IApplicationReadDbContext readDbContext,
        TimeProvider timeProvider,
        IOptions<ImportSettings> settings,
        ILogger<NothingToTranslateMarker> logger)
    {
        _translationRepository = translationRepository;
        _unitOfWork = unitOfWork;
        _readDbContext = readDbContext;
        _timeProvider = timeProvider;
        _settings = settings.Value;
        _logger = logger;
    }

    private async Task<int> MarkPageAsync(IReadOnlyList<Translation> page, CancellationToken cancellationToken)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        int changedRows = 0;
        TranslationId? firstChangedId = null;
        foreach (Translation translation in page)
        {
            if (!translation.ApplyNothingToTranslateRule(now))
            {
                continue;
            }

            firstChangedId ??= translation.Id;
            changedRows++;
        }

        if (firstChangedId is not { } verifyId)
        {
            return 0;
        }

        // The page is one transaction, so one of its rows tells whether a commit hidden by a fault landed.
        await _unitOfWork.SaveChangesInTransactionAsync(
            verifyCancellationToken => _readDbContext.Translations.AnyAsync(
                row => row.Id == verifyId && row.Status == TranslationStatus.NothingToTranslate,
                verifyCancellationToken),
            cancellationToken);

        return changedRows;
    }

    [LoggerMessage(EventId = EventIds.NothingToTranslatePageDone, Level = LogLevel.Information,
        Message = "Checked {CheckedRows} untranslated rows so far, {ChangedRows} have nothing to translate")]
    private static partial void LogPageDone(ILogger logger, int checkedRows, int changedRows);

    [LoggerMessage(EventId = EventIds.NothingToTranslateStepDone, Level = LogLevel.Information,
        Message = "Done: checked {CheckedRows} untranslated rows and marked {ChangedRows} as nothing to translate")]
    private static partial void LogStepDone(ILogger logger, int checkedRows, int changedRows);
}
