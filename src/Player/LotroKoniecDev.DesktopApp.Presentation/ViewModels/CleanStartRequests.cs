using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Primitives.Constants;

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
    private readonly IFileProbe _probe;

    public event EventHandler? Requested;

    /// <summary>
    /// Not while a request waits for its „Graj” or the game file is set aside, and not for a game file that is already
    /// the launcher's clean one: a patch from zero repairs it, with no second 2 GB download. A few file lookups and no
    /// open of the game file, because the settings window asks on the UI thread.
    /// </summary>
    public bool CanRequest(string datFilePath)
    {
        CleanStartMarks marks = _files.ReadMarks(_workspace.FilesFor(datFilePath));
        return !marks.IsRequested
            && !marks.IsClean
            && !_probe.FileExists(Path.Combine(Path.GetDirectoryName(datFilePath) ?? string.Empty, DatFileConstants.SetAsideDatFileName));
    }

    public Result Request(string datFilePath)
    {
        Result requested = _files.RequestCleanStart(_workspace.FilesFor(datFilePath));
        if (requested.IsSuccess)
        {
            Requested?.Invoke(this, EventArgs.Empty);
        }

        return requested;
    }

    public CleanStartRequests(ICleanStartFiles files, IDesktopPatchWorkspace workspace, IFileProbe probe)
    {
        _files = files;
        _workspace = workspace;
        _probe = probe;
    }
}
