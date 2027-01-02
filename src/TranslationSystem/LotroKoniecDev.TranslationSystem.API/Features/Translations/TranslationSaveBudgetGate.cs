using System.Data.Common;
using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.API.Auth.CurrentUserAccessing;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Persistence.SaveBudget;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace LotroKoniecDev.TranslationSystem.API.Features.Translations;

/// <summary>
/// The steps every translation write shares: the checks on the typed text and on the text it replaces, the
/// permits of the daily save budget (ADR-0072) and the overwrite log line. The save and the copy into
/// identical rows both call it, so the two cannot drift apart (#1587). Its log lines go to the caller's
/// logger, so each names its endpoint.
/// </summary>
internal sealed partial class TranslationSaveBudgetGate
{
    private readonly ICurrentUserAccessor _currentUserAccessor;
    private readonly ITranslationSaveLedger _saveLedger;
    private readonly IOptions<TranslationSaveBudgetSettings> _saveBudgetSettings;

    /// <summary>
    /// The row must take a proposal (it is not removed, and it has something to translate) and the Polish must
    /// keep the English placeholder count (#1437). The validator cannot see the row, so this runs in the
    /// handler, before any permit.
    /// </summary>
    public static Result CheckWritable(Translation translation, string translatedText)
    {
        ArgumentNullException.ThrowIfNull(translation);

        Result canPropose = translation.CheckCanPropose();
        if (canPropose.IsFailure)
        {
            return canPropose;
        }

        return translation.Source.CheckPlaceholderCountOf(translatedText);
    }

    /// <summary>
    /// The save must name the text the page showed, so nobody replaces a text they never saw (#1589). A row
    /// that already shows the typed text passes whatever tag came with it: there is nothing to replace. It runs
    /// before any permit, so a refused save spends nothing.
    /// </summary>
    public static Result CheckShownText(
        ILogger logger,
        TranslatorId translatorId,
        Translation translation,
        string typedText,
        IReadOnlyList<EntityTagHeaderValue> seenTags)
    {
        if (seenTags.Count == 0)
        {
            LogSaveWithNoTextTagRefused(
                logger, translatorId.Value, translation.FragmentKey.FileId, translation.FragmentKey.GossipId);
            return Result.Failure(TranslatedTextPreconditionErrors.TextTagRequired);
        }

        if (translation.Shows(typedText) || TranslatedTextETag.IsNamedBy(seenTags, translation.ShownText))
        {
            return Result.Success();
        }

        LogStaleSaveRefused(
            logger, translation.FragmentKey.FileId, translation.FragmentKey.GossipId, translatorId.Value);
        return Result.Failure(TranslatedTextPreconditionErrors.StaleText);
    }

    /// <summary>
    /// One permit per row the action saves (ADR-0072 §4 and its amendment of 2026-11-27). The first
    /// <paramref name="overwrites"/> of them are for the rows whose Polish the action replaces. The ids exist
    /// before anything is recorded, so a caller can hand them back whatever fails.
    /// </summary>
    public static IReadOnlyList<TranslationSavePermit> NewPermits(int saves, int overwrites, DateTimeOffset now)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(saves, 1);

        return Enumerable.Range(0, saves)
            .Select(index => new TranslationSavePermit(Guid.CreateVersion7(now), index < overwrites))
            .ToList();
    }

    /// <summary>
    /// Refuses an action that cannot fit before it loads a row or writes a permit, so a refused fill costs two
    /// counts, however large its group (ADR-0072 amendment of 2026-11-27). Parallel actions can all pass it;
    /// <see cref="SpendAsync"/> still decides. Nothing was spent, so the refusal is an Information line, not
    /// the budget Warning the owner's alert counts (#977).
    /// </summary>
    public async Task<Result> CheckRoomAsync(
        ILogger logger,
        TranslatorId translatorId,
        int saves,
        int overwrites,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!_currentUserAccessor.HasDailySaveBudget())
        {
            return Result.Success();
        }

        TranslationSaveBudgetSettings settings = _saveBudgetSettings.Value;
        TranslationSaveCounts counts = await _saveLedger.CountAsync(
            translatorId, now, TimeSpan.FromHours(settings.WindowHours), cancellationToken);
        TranslationSaveCounts withThisAction = new(counts.Saves + saves, counts.Overwrites + overwrites);

        TranslationSaveBudgetVerdict verdict = TranslationSaveBudget.Judge(withThisAction, overwrites > 0, settings);
        if (verdict.RefusedBy is not TranslationSaveBudgetKind refusedBy)
        {
            return Result.Success();
        }

        (int used, int limit, Error error) = RefusalOf(refusedBy, counts, saves, settings);
        int needed = refusedBy is TranslationSaveBudgetKind.Overwrites ? overwrites : saves;
        LogFillRefused(logger, translatorId.Value, needed, used, settings.WindowHours, refusedBy, limit);
        return Result.Failure(error);
    }

    /// <summary>
    /// Records the permits of a plain translator and judges them together; a refusal hands every one back.
    /// Any other caller only clears the expired rows (ADR-0072 amendment of 2026-11-21).
    /// </summary>
    public async Task<Result> SpendAsync(
        ILogger logger,
        TranslatorId translatorId,
        IReadOnlyList<TranslationSavePermit> permits,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(permits);

        TranslationSaveBudgetSettings settings = _saveBudgetSettings.Value;
        TimeSpan window = TimeSpan.FromHours(settings.WindowHours);

        if (!_currentUserAccessor.HasDailySaveBudget())
        {
            // Without this, rows would wait for a plain translator's save, and there may be none once
            // every regular translator is a Reviewer (#1488).
            await _saveLedger.DeleteExpiredAsync(now, window, cancellationToken);
            return Result.Success();
        }

        int saves = permits.Count;
        bool replacesPolish = permits.Any(permit => permit.ReplacedPolish);
        List<Guid> permitIds = permits.Select(permit => permit.Id).ToList();

        TranslationSaveCounts counts = await _saveLedger.RecordAsync(permits, translatorId, now, window, cancellationToken);

        TranslationSaveBudgetVerdict verdict = TranslationSaveBudget.Judge(counts, replacesPolish, settings);

        if (verdict.RefusedBy is TranslationSaveBudgetKind refusedBy)
        {
            // Not the request's token: a client that leaves now must not keep a refused permit.
            await _saveLedger.RemoveAsync(permitIds, CancellationToken.None);
            (int count, int limit, Error error) = RefusalOf(refusedBy, counts, saves, settings);
            LogSaveBudget(
                logger, translatorId.Value, refusedBy, TranslationSaveBudgetOutcome.Refused,
                count, limit, settings.WindowHours);
            return Result.Failure(error);
        }

        // Every save at or above a threshold, not only the crossing one: two parallel saves can both skip the
        // exact number, and the alert looks back one hour.
        if (verdict.SavesAtAlertThreshold)
        {
            LogSaveBudget(
                logger, translatorId.Value, TranslationSaveBudgetKind.Saves, TranslationSaveBudgetOutcome.AlertThreshold,
                counts.Saves, settings.SaveLimit, settings.WindowHours);
        }

        if (verdict.OverwritesAtAlertThreshold)
        {
            LogSaveBudget(
                logger, translatorId.Value, TranslationSaveBudgetKind.Overwrites, TranslationSaveBudgetOutcome.AlertThreshold,
                counts.Overwrites, settings.OverwriteLimit, settings.WindowHours);
        }

        return Result.Success();
    }

    /// <summary>
    /// Gives a failed fill's permits back (ADR-0072 amendment of 2026-11-27). Never on the request's token,
    /// and a failure here is logged, not thrown, so the write's own error reaches the caller. A caller with no
    /// budget took none.
    /// </summary>
    public async Task HandBackAsync(ILogger logger, TranslatorId translatorId, IReadOnlyList<TranslationSavePermit> permits)
    {
        ArgumentNullException.ThrowIfNull(permits);

        if (!_currentUserAccessor.HasDailySaveBudget())
        {
            return;
        }

        try
        {
            await _saveLedger.RemoveAsync(permits.Select(permit => permit.Id).ToList(), CancellationToken.None);
        }
        catch (Exception exception) when (exception is DbException or RetryLimitExceededException)
        {
            LogPermitsNotHandedBack(logger, exception, translatorId.Value, permits.Count);
        }
    }

    /// <summary>
    /// Only after the commit, so a refused or conflicting save never counts as an overwrite in the daily
    /// report (ADR-0072 §6).
    /// </summary>
    public void LogOverwrite(
        ILogger logger,
        TranslatorId translatorId,
        int fileId,
        long gossipId,
        TranslationStatus previousStatus)
        => LogTranslationOverwritten(
            logger, translatorId.Value, fileId, gossipId, previousStatus, _currentUserAccessor.HasDailySaveBudget());

    public TranslationSaveBudgetGate(
        ICurrentUserAccessor currentUserAccessor,
        ITranslationSaveLedger saveLedger,
        IOptions<TranslationSaveBudgetSettings> saveBudgetSettings)
    {
        _currentUserAccessor = currentUserAccessor;
        _saveLedger = saveLedger;
        _saveBudgetSettings = saveBudgetSettings;
    }

    /// <summary>The refusal's answer (ADR-0072 §5), with the count and the limit of the budget it names.</summary>
    private static (int Count, int Limit, Error Error) RefusalOf(
        TranslationSaveBudgetKind refusedBy,
        TranslationSaveCounts counts,
        int saves,
        TranslationSaveBudgetSettings settings) =>
        refusedBy switch
        {
            TranslationSaveBudgetKind.Saves when saves > 1 => (counts.Saves, settings.SaveLimit,
                TranslationSaveBudgetErrors.FillExceedsSaveBudget(saves, settings.SaveLimit, settings.WindowHours)),
            TranslationSaveBudgetKind.Saves => (counts.Saves, settings.SaveLimit,
                TranslationSaveBudgetErrors.SaveBudgetExhausted(settings.SaveLimit, settings.WindowHours)),
            _ => (counts.Overwrites, settings.OverwriteLimit,
                TranslationSaveBudgetErrors.OverwriteBudgetExhausted(settings.OverwriteLimit, settings.WindowHours))
        };

    [LoggerMessage(EventId = EventIds.TranslationOverwritten, Level = LogLevel.Information,
        Message = TranslationSaveBudgetLogText.OverwrittenTemplate)]
    private static partial void LogTranslationOverwritten(
        ILogger logger, Guid translatorId, int fileId, long gossipId, TranslationStatus previousStatus, bool budgeted);

    [LoggerMessage(EventId = EventIds.TranslationSaveRefusedAsStale, Level = LogLevel.Information,
        Message = TranslationSaveBudgetLogText.StaleSaveRefusedTemplate)]
    private static partial void LogStaleSaveRefused(ILogger logger, int fileId, long gossipId, Guid translatorId);

    [LoggerMessage(EventId = EventIds.TranslationSaveRefusedWithNoTextTag, Level = LogLevel.Information,
        Message = TranslationSaveBudgetLogText.SaveWithNoTextTagRefusedTemplate)]
    private static partial void LogSaveWithNoTextTagRefused(ILogger logger, Guid translatorId, int fileId, long gossipId);

    [LoggerMessage(EventId = EventIds.TranslationSaveBudgetWarning, Level = LogLevel.Warning,
        Message = TranslationSaveBudgetLogText.BudgetTemplate)]
    private static partial void LogSaveBudget(
        ILogger logger,
        Guid translatorId,
        TranslationSaveBudgetKind budget,
        TranslationSaveBudgetOutcome outcome,
        int count,
        int limit,
        int windowHours);

    [LoggerMessage(EventId = EventIds.IdenticalRowsFillRefused, Level = LogLevel.Information,
        Message = TranslationSaveBudgetLogText.FillRefusedTemplate)]
    private static partial void LogFillRefused(
        ILogger logger,
        Guid translatorId,
        int needed,
        int used,
        int windowHours,
        TranslationSaveBudgetKind budget,
        int limit);

    [LoggerMessage(EventId = EventIds.TranslationSavePermitsNotHandedBack, Level = LogLevel.Warning,
        Message = "Translator {TranslatorId} keeps {PermitCount} save permits of a failed fill until they expire")]
    private static partial void LogPermitsNotHandedBack(
        ILogger logger, Exception exception, Guid translatorId, int permitCount);
}
