using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Domain.Core.Monads;

namespace LotroKoniecDev.DesktopApp.Presentation.ViewModels;

/// <summary>
/// „Napraw teksty” in the settings window (spec 0022). The next „Graj” carries it out. An open question about
/// the rights to the game folder may be about a run without it, so a request closes that question, as a save of
/// the settings does.
/// </summary>
public sealed class CleanStartRequests
{
    private readonly ICleanStartFiles _files;
    private readonly IDesktopPatchWorkspace _workspace;

    public event EventHandler? Requested;

    /// <summary>A request waits for its „Graj”, or the game file is set aside and waits for the launcher's new one.</summary>
    public bool IsUnderWay(string datFilePath) =>
        _files.ReadMarks(_workspace.FilesFor(datFilePath)).IsRequested || _files.Inspect(datFilePath).HasSetAside;

    public Result Request(string datFilePath)
    {
        Result requested = _files.RequestCleanStart(_workspace.FilesFor(datFilePath));
        if (requested.IsSuccess)
        {
            Requested?.Invoke(this, EventArgs.Empty);
        }

        return requested;
    }

    public CleanStartRequests(ICleanStartFiles files, IDesktopPatchWorkspace workspace)
    {
        _files = files;
        _workspace = workspace;
    }
}
