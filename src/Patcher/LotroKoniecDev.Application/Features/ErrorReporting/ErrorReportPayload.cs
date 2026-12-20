namespace LotroKoniecDev.Application.Features.ErrorReporting;

/// <summary>
/// The two texts of a report, exactly as they go out. The preview shows them, "Skopiuj raport" copies them and
/// the sender sends them, so there is no second rendering to keep in step (spec 0020).
/// </summary>
/// <param name="LogText">Empty when the log could not be read. The report then has no attachment.</param>
public sealed record ErrorReportPayload(Guid EventId, string EventJson, string LogText)
{
    public const string AppLogFileName = "LotroPoPolsku.log";

    /// <summary>The number as Sentry shows it: 32 hex characters with no dashes.</summary>
    public string ReportNumber => EventId.ToString("N");

    /// <summary>The name of the log's attachment in Sentry.</summary>
    public string AttachmentFileName { get; init; } = AppLogFileName;
}
