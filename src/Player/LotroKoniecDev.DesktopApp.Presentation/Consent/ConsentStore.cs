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
    private ConsentDocument? _answer;
    private bool _isLoaded;

    /// <summary>Raised after every change of an answer, whether the write worked or not.</summary>
    public event EventHandler? Changed;

    public bool AllowsCrashReports => _answer is { CrashReports.Allowed: true };

    public bool AllowsUsageStatistics => _answer is { UsageStatistics.Allowed: true };

    public bool IsQuestionDue => _answer is null;

    /// <summary>Why the last write failed, or <c>null</c> when it worked.</summary>
    public ErrorReportFailure? LastSaveFailure { get; private set; }

    /// <summary>Reads the file once per run. A later call changes nothing, so the answer in use is the one written last.</summary>
    public void Load()
    {
        if (_isLoaded)
        {
            return;
        }

        _isLoaded = true;
        _answer = Read();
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
    public bool Answer(bool allowsCrashReports, bool allowsUsageStatistics)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        return Save(new ConsentDocument(
            ConsentTexts.Version,
            _answer?.AskedAt ?? now,
            Choice(_answer?.CrashReports, allowsCrashReports, now),
            Choice(_answer?.UsageStatistics, allowsUsageStatistics, now)));
    }

    public bool SetCrashReports(bool allowed) => Answer(allowed, AllowsUsageStatistics);

    public bool SetUsageStatistics(bool allowed) => Answer(AllowsCrashReports, allowed);

    public ConsentStore(IConsentFile file, TimeProvider timeProvider, ILogger<ConsentStore> logger)
    {
        _file = file;
        _timeProvider = timeProvider;
        _logger = logger;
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
        _answer = answer;
        LastSaveFailure = null;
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
            written = false;
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return written;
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
}
