using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Primitives.Constants;

namespace LotroKoniecDev.DesktopApp.Presentation.ViewModels;

/// <summary>
/// „Napraw teksty” in the settings window (spec 0022). The next „Graj” carries it out. An open question about
/// the rights to the game folder may be about a run without it, so a request or its withdrawal closes that question,
/// as a save of the settings does.
/// </summary>
public sealed class CleanStartRequests
{
    private readonly ICleanStartFiles _files;
    private readonly IDesktopPatchWorkspace _workspace;
    private readonly IFileProbe _probe;

    public event EventHandler? Changed;

    /// <summary>
    /// Not while a request waits for its „Graj” or the game file is set aside, and not for a game file that is already
    /// the launcher's clean one: a patch from zero repairs it, with no second 2 GB download. A few file lookups and no
    /// open of the game file, because the settings window asks on the UI thread.
    /// </summary>
    public bool CanRequest(string datFilePath)
    {
        CleanStartMarks marks = MarksOf(datFilePath);
        return !marks.IsRequested && !marks.IsClean && !IsSetAside(datFilePath);
    }

    public bool IsRequested(string datFilePath) => MarksOf(datFilePath).IsRequested;

    /// <summary>Only while nothing is set aside: once the game file is moved, the next „Graj” has to settle it.</summary>
    public bool CanWithdraw(string datFilePath) => IsRequested(datFilePath) && !IsSetAside(datFilePath);

    public Result Request(string datFilePath) => Notify(_files.RequestCleanStart(_workspace.FilesFor(datFilePath)));

    public Result Withdraw(string datFilePath) => Notify(_files.WithdrawCleanStart(_workspace.FilesFor(datFilePath)));

    public CleanStartRequests(ICleanStartFiles files, IDesktopPatchWorkspace workspace, IFileProbe probe)
    {
        _files = files;
        _workspace = workspace;
        _probe = probe;
    }

    private CleanStartMarks MarksOf(string datFilePath) => _files.ReadMarks(_workspace.FilesFor(datFilePath));

    private bool IsSetAside(string datFilePath) =>
        _probe.FileExists(Path.Combine(Path.GetDirectoryName(datFilePath) ?? string.Empty, DatFileConstants.SetAsideDatFileName));

    private Result Notify(Result changed)
    {
        if (changed.IsSuccess)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return changed;
    }
}
