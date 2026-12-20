using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using LotroKoniecDev.Domain.Core.Errors;

namespace LotroKoniecDev.Application.Features.ErrorReporting;

/// <summary>
/// Builds the two texts of a report in Sentry's event format (spec 0020, "What a report holds"). Every value
/// a name can hide in goes through the scrubber before it becomes JSON, where a name would be harder to find.
/// </summary>
public sealed class ErrorReportBuilder
{
    public const int MaxCommentLength = 1000;

    /// <summary>Types of ours. Sentry folds away the frames of every other module.</summary>
    private const string OwnModulePrefix = "LotroKoniecDev.";

    /// <summary>
    /// The relaxed encoder keeps Polish letters, quotes and <c>&lt;user&gt;</c> readable, because the player
    /// reads this text. It is safe here: the text goes to an API and a text box, never into a web page.
    /// </summary>
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
        NewLine = "\n"
    };

    private readonly ErrorReportScrubber _scrubber;

    public Result<ErrorReportPayload> Build(ErrorReportDraft draft, string? comment)
    {
        ArgumentNullException.ThrowIfNull(draft);

        string trimmedComment = comment?.Trim() ?? string.Empty;
        if (trimmedComment.Length > MaxCommentLength)
        {
            return Result.Failure<ErrorReportPayload>(DomainErrors.ErrorReport.CommentTooLong(MaxCommentLength));
        }

        return Result.Success(new ErrorReportPayload(
            draft.EventId,
            JsonSerializer.Serialize(ToEvent(draft, trimmedComment), JsonOptions),
            // A placeholder can be longer than the name it replaces.
            DesktopLogTail.Fit(_scrubber.Scrub(draft.LogText), draft.MaxLogLines))
        {
            AttachmentFileName = draft.AttachmentFileName
        });
    }

    public ErrorReportBuilder(ErrorReportScrubber scrubber)
    {
        _scrubber = scrubber;
    }

    private EventDto ToEvent(ErrorReportDraft draft, string comment)
    {
        ErrorReportFailure failure = draft.Failure;
        return new EventDto(
            draft.EventId.ToString("N"),
            draft.OccurredAt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
            Platform: "csharp",
            Level: draft.IsCrash ? "fatal" : "error",
            Release: SentryRelease.Name(draft.Versions.App),
            Environment: SentryRelease.Environment(draft.Versions.App),
            ToTags(draft),
            new ContextsDto(new VersionDto("Windows", draft.Versions.OperatingSystem), new VersionDto(".NET", draft.Versions.Runtime)),
            new SdkDto("lotro-po-polsku", draft.Versions.App, new SdkSettingsDto(InferIp: "never")),
            failure.Exception is null ? [failure.Step, failure.Code] : null,
            failure.Exception is null ? new MessageDto(_scrubber.Scrub(failure.Message)) : null,
            failure.Exception is { } exception ? new ExceptionsDto(ToExceptions(exception, isHandled: !draft.IsCrash)) : null,
            comment.Length == 0 ? null : new Dictionary<string, string> { ["comment"] = _scrubber.Scrub(comment) });
    }

    /// <summary>A report with no <c>send</c> tag was sent by a click, so a click report keeps the text spec 0020 pins.</summary>
    private static Dictionary<string, string> ToTags(ErrorReportDraft draft)
    {
        Dictionary<string, string> tags = new() { ["step"] = draft.Failure.Step, ["code"] = draft.Failure.Code };
        if (draft.IsSentAutomatically)
        {
            tags["send"] = "auto";
        }

        return tags;
    }

    /// <summary>Sentry wants the innermost exception first and shows the last one as the title.</summary>
    private List<ExceptionDto> ToExceptions(ErrorReportException exception, bool isHandled) =>
        exception.InnerExceptions
            .SelectMany(inner => ToExceptions(inner, isHandled))
            .Append(new ExceptionDto(
                exception.Type,
                _scrubber.Scrub(exception.Message),
                new MechanismDto("generic", isHandled),
                exception.Frames.Count == 0 ? null : new StackTraceDto(exception.Frames.Reverse().Select(ToFrame).ToList())))
            .ToList();

    private static FrameDto ToFrame(ErrorReportFrame frame) =>
        new(
            frame.Module,
            frame.Function,
            frame.FileName,
            frame.Line,
            InApp: frame.Module.StartsWith(OwnModulePrefix, StringComparison.Ordinal));

    private sealed record EventDto(
        string EventId,
        string Timestamp,
        string Platform,
        string Level,
        string Release,
        string Environment,
        IReadOnlyDictionary<string, string> Tags,
        ContextsDto Contexts,
        SdkDto Sdk,
        IReadOnlyList<string>? Fingerprint,
        MessageDto? Message,
        ExceptionsDto? Exception,
        IReadOnlyDictionary<string, string>? Extra);

    private sealed record ContextsDto(VersionDto Os, VersionDto Runtime);

    private sealed record VersionDto(string Name, string Version);

    private sealed record SdkDto(string Name, string Version, SdkSettingsDto Settings);

    private sealed record SdkSettingsDto(string InferIp);

    private sealed record MessageDto(string Formatted);

    private sealed record ExceptionsDto(IReadOnlyList<ExceptionDto> Values);

    private sealed record ExceptionDto(string Type, string Value, MechanismDto Mechanism, StackTraceDto? Stacktrace);

    private sealed record MechanismDto(string Type, bool Handled);

    private sealed record StackTraceDto(IReadOnlyList<FrameDto> Frames);

    private sealed record FrameDto(string Module, string Function, string? Filename, int? Lineno, bool InApp);
}
