using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.Messaging;
using LotroKoniecDev.Application.Features.CleanStart;
using LotroKoniecDev.DesktopApp.Presentation.Settings;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Primitives.Constants;

namespace LotroKoniecDev.DesktopApp.Presentation.Uninstall;

/// <summary>
/// The uninstaller's question „Przywrócić angielską wersję gry?” (spec 0022, owner decision of 2026-12-14). The
/// uninstaller starts the app with <see cref="Argument"/> after its own "remove?" confirmation and goes on whatever
/// happens here. A clean start the player left half way is settled first, as the next „Graj” would settle it, so the
/// question is about one game file: the Polish one, or the launcher's clean one, which needs no question.
/// </summary>
public sealed class EnglishRestoreQuestion
{
    /// <summary>The installer's copy is <c>RestoreEnglishArgument</c> in <c>installer/LotroPoPolsku.iss</c>.</summary>
    public const string Argument = "/restore-english";

    private readonly DesktopSettingsStore _store;
    private readonly IDesktopPatchWorkspace _workspace;
    private readonly IFileProbe _probe;
    private readonly IGameProcessDetector _processDetector;
    private readonly IQueryHandler<FindEnglishRestoreQuery, Result<bool>> _findHandler;
    private readonly ICommandHandler<SettleCleanStartCommand, Result<CleanStartSettlement>> _settleHandler;
    private readonly ICommandHandler<RestoreEnglishCommand, Result> _restoreHandler;

    /// <param name="ask">Shows the question with „Nie” as the default; <c>true</c> for „Tak”.</param>
    /// <param name="warn">Says why the game stayed as it was.</param>
    public async Task RunAsync(Func<string, bool> ask, Action<string> warn)
    {
        ArgumentNullException.ThrowIfNull(ask);
        ArgumentNullException.ThrowIfNull(warn);

        // The store's own check: any program of the player can change config.json (ADR-0067 §7).
        _store.Load();
        if (_store.Current.GameFolder is not { } folder || !_store.ContainsGame(folder))
        {
            return;
        }

        string datFilePath = Path.Combine(folder, DatFileConstants.DatFileName);
        string setAsidePath = Path.Combine(folder, DatFileConstants.SetAsideDatFileName);
        DesktopPatchFiles files = _workspace.FilesFor(datFilePath);

        // A file set aside next to a clean game file waits for a delete that failed once; no „Graj” comes after this.
        if (!_probe.FileExists(setAsidePath) && !await ShouldAskAsync(datFilePath, files))
        {
            return;
        }

        // Before the settle too: it renames and deletes, and the launcher may be about to write the file.
        if (_processDetector.IsLotroRunning())
        {
            warn(EnglishRestoreTexts.GameRunning);
            return;
        }

        Result<CleanStartSettlement> settled = await _settleHandler.Handle(
            new SettleCleanStartCommand(datFilePath, files), CancellationToken.None);
        if (settled.IsFailure)
        {
            warn(EnglishRestoreTexts.Failed(folder));
            return;
        }

        if (settled.Value is CleanStartSettlement.NotFinished)
        {
            warn(EnglishRestoreTexts.LauncherStillWriting);
            return;
        }

        if (settled.Value is CleanStartSettlement.SettledOldFileKept)
        {
            warn(EnglishRestoreTexts.OldFileKept(setAsidePath));
            return;
        }

        if (!await ShouldAskAsync(datFilePath, files) || !ask(EnglishRestoreTexts.Question(folder)))
        {
            return;
        }

        Result restored = await _restoreHandler.Handle(new RestoreEnglishCommand(datFilePath, files), CancellationToken.None);
        if (restored.IsFailure)
        {
            warn(restored.Error.Code == DomainErrors.GameLaunch.AlreadyRunningCode
                ? EnglishRestoreTexts.GameRunning
                : EnglishRestoreTexts.Failed(folder));
        }
    }

    public EnglishRestoreQuestion(
        DesktopSettingsStore store,
        IDesktopPatchWorkspace workspace,
        IFileProbe probe,
        IGameProcessDetector processDetector,
        IQueryHandler<FindEnglishRestoreQuery, Result<bool>> findHandler,
        ICommandHandler<SettleCleanStartCommand, Result<CleanStartSettlement>> settleHandler,
        ICommandHandler<RestoreEnglishCommand, Result> restoreHandler)
    {
        _store = store;
        _workspace = workspace;
        _probe = probe;
        _processDetector = processDetector;
        _findHandler = findHandler;
        _settleHandler = settleHandler;
        _restoreHandler = restoreHandler;
    }

    private async Task<bool> ShouldAskAsync(string datFilePath, DesktopPatchFiles files) =>
        await _findHandler.Handle(new FindEnglishRestoreQuery(datFilePath, files), CancellationToken.None)
            is { IsSuccess: true, Value: true };
}
