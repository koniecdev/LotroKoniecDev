using System.Text.Json;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.DesktopApp.Presentation.Consent;

/// <summary>
/// The player's two consents and the one gate every automatic send asks right before its request (spec 0021). The
/// file is input from outside our trust boundary (ADR-0067 §7): a file with a missing or wrong value, or an answer
/// to other texts, reads as no answer, so both purposes are off and the question is due.
/// </summary>
public sealed partial class ConsentStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        WriteIndented = true
    };

    private readonly IConsentFile _file;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ConsentStore> _logger;
    private bool _isLoaded;

    /// <summary>Raised after every change of the answer in use, whether the file has it or not.</summary>
    public event EventHandler? Changed;

    public bool AllowsCrashReports => Current is { CrashReports.Allowed: true };

    public bool AllowsUsageStatistics => Current is { UsageStatistics.Allowed: true };

    public bool IsQuestionDue => Current is null;

    /// <summary>Why the last write failed, or <c>null</c> when it worked.</summary>
    public ErrorReportFailure? LastSaveFailure { get; private set; }

    /// <summary>
    /// The last write failed and the file was deleted instead, so the next start reads no answer and asks again. When
    /// the delete failed too, the old answer comes back at the next start (#1737).
    /// </summary>
    public bool IsDeletedAfterFailedSave { get; private set; }

    private ConsentDocument? Current
    {
        get
        {
            Load();
            return field;
        }
        set;
    }

    /// <summary>
    /// Reads the file once per run. Every member that reads the answer loads it first, so no caller can ask before the
    /// answer on disk is known. A write before any read counts as loaded, and a later call changes nothing, so the
    /// answer in use is the last one given in this run.
    /// </summary>
    public void Load()
    {
        if (_isLoaded)
        {
            return;
        }

        _isLoaded = true;
        Current = Read();
    }

    /// <summary>
    /// "Asked, both off" for the current texts, written before the question shows. The app shows it only when this
    /// write worked, so a question window that breaks can never come back at every start.
    /// </summary>
    public bool MarkAsked()
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        return Save(new ConsentDocument(ConsentTexts.Version, now, new ConsentChoiceDocument(false, now), new ConsentChoiceDocument(false, now)));
    }

    /// <returns><c>false</c> when the file could not be written; the answer still holds until the app closes.</returns>
    public bool Answer(bool allowsCrashReports, bool allowsUsageStatistics) =>
        Save(NewAnswer(allowsCrashReports, allowsUsageStatistics));

    /// <summary>
    /// Uses an answer until the app closes and never writes or deletes the file, so the next start does what the error
    /// of the last failed save said (#1791).
    /// </summary>
    public void HoldForThisRun(bool allowsCrashReports, bool allowsUsageStatistics)
    {
        Current = NewAnswer(allowsCrashReports, allowsUsageStatistics);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool SetCrashReports(bool allowed) => Answer(allowed, AllowsUsageStatistics);

    public bool SetUsageStatistics(bool allowed) => Answer(AllowsCrashReports, allowed);

    public ConsentStore(IConsentFile file, TimeProvider timeProvider, ILogger<ConsentStore> logger)
    {
        _file = file;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    private ConsentDocument NewAnswer(bool allowsCrashReports, bool allowsUsageStatistics)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        return new ConsentDocument(
            ConsentTexts.Version,
            Current?.AskedAt ?? now,
            Choice(Current?.CrashReports, allowsCrashReports, now),
            Choice(Current?.UsageStatistics, allowsUsageStatistics, now));
    }

    /// <summary>A box the player did not change keeps the time it was last changed.</summary>
    private static ConsentChoiceDocument Choice(ConsentChoiceDocument? current, bool allowed, DateTimeOffset now) =>
        current is { } kept && kept.Allowed == allowed ? kept : new ConsentChoiceDocument(allowed, now);

    private ConsentDocument? Read()
    {
        string json;
        try
        {
            if (!_file.Exists())
            {
                return null;
            }

            json = _file.Read();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogUnreadable(_logger, ex);
            return null;
        }

        ConsentDocument document;
        try
        {
            document = JsonSerializer.Deserialize<ConsentDocument>(json, JsonOptions)
                ?? throw new JsonException("The consent file holds no answer.");
        }
        catch (JsonException ex)
        {
            LogBroken(_logger, ex);
            return null;
        }

        if (document.TextVersion != ConsentTexts.Version)
        {
            LogOtherTexts(_logger, document.TextVersion, ConsentTexts.Version);
            return null;
        }

        return document;
    }

    private bool Save(ConsentDocument answer)
    {
        _isLoaded = true;
        Current = answer;
        LastSaveFailure = null;
        IsDeletedAfterFailedSave = false;
        bool written;
        try
        {
            _file.Write(JsonSerializer.Serialize(answer, JsonOptions));
            written = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogSaveFailed(_logger, ex);
            LastSaveFailure = ErrorReportFailures.From(ErrorReportFailures.SaveConsentStep, ErrorReportFailures.SaveConsentFailedCode, ex);
            IsDeletedAfterFailedSave = TryDelete();
            written = false;
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return written;
    }

    /// <summary>
    /// No file means no answer, so a consent the player took back stays off at the next start although the write
    /// failed. Deleting needs no free space, so it works on a full disk (#1737).
    /// </summary>
    private bool TryDelete()
    {
        try
        {
            _file.Delete();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogDeleteFailed(_logger, ex);
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The consent file could not be read, so both consents are off and the app asks again")]
    private static partial void LogUnreadable(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The consent file is broken, so both consents are off and the app asks again")]
    private static partial void LogBroken(ILogger logger, Exception exception);

    /// <summary>Information: a new version of the texts asks again on purpose (spec 0021).</summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "The consent file answers texts {Found}, not {Current}, so the app asks again")]
    private static partial void LogOtherTexts(ILogger logger, int found, int current);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The consent file could not be written; the answer holds until the app closes")]
    private static partial void LogSaveFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The consent file could not be deleted after a failed write, so the old answer comes back at the next start")]
    private static partial void LogDeleteFailed(ILogger logger, Exception exception);
}
