using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.AppUpdating;
using LotroKoniecDev.Application.Features.ErrorReporting;

namespace LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;

/// <summary>
/// A log a report can carry, with its limit and the texts that name it. They are picked together, so the installer's
/// log never shows under the texts of the app's log (#1723).
/// </summary>
public sealed class ErrorReportLogSource
{
    public IDesktopLogReader Reader { get; }

    public string AttachmentFileName { get; }

    public int MaxLines { get; }

    /// <summary>The note under the button when the report holds this log.</summary>
    public string Note { get; }

    public string PreviewLabel { get; }

    public string MissingText { get; }

    internal static ErrorReportLogSource ForAppLog(IDesktopLogReader reader) =>
        new(
            reader,
            ErrorReportPayload.AppLogFileName,
            DesktopLogTail.MaxLines,
            ErrorReportTexts.Note,
            ErrorReportTexts.AppLogLabel,
            ErrorReportTexts.AppLogMissing);

    /// <summary>The whole log of one attempt, within the byte limit (owner decision on #1723).</summary>
    internal static ErrorReportLogSource ForInstallerLog(IDesktopLogReader reader) =>
        new(
            reader,
            DesktopReleasePolicy.InstallerLogFileName,
            DesktopLogTail.AllLines,
            ErrorReportTexts.InstallerNote,
            ErrorReportTexts.InstallerLogLabel,
            ErrorReportTexts.InstallerLogMissing);

    private ErrorReportLogSource(
        IDesktopLogReader reader,
        string attachmentFileName,
        int maxLines,
        string note,
        string previewLabel,
        string missingText)
    {
        ArgumentNullException.ThrowIfNull(reader);

        Reader = reader;
        AttachmentFileName = attachmentFileName;
        MaxLines = maxLines;
        Note = note;
        PreviewLabel = previewLabel;
        MissingText = missingText;
    }
}
