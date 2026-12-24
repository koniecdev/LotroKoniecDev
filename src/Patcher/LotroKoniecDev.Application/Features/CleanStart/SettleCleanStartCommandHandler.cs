using System.Globalization;
using FluentValidation;
using FluentValidation.Results;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.DatFilesServices;
using LotroKoniecDev.Application.Abstractions.Messaging;
using LotroKoniecDev.Application.Extensions;
using LotroKoniecDev.Domain.Models;
using LotroKoniecDev.Primitives.Enums;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.Application.Features.CleanStart;

/// <summary>
/// The „Graj” after a clean start (spec 0022, R4). The new file stays only when the launcher finished a whole
/// game file. Otherwise the old file goes back (owner decision of 2026-12-14), so the player never ends up
/// without a game. The patch state is cleared only here, never at the move: a file that goes back needs its
/// ledger (ADR-0047 §4).
/// </summary>
internal sealed partial class SettleCleanStartCommandHandler
    : ICommandHandler<SettleCleanStartCommand, Result<CleanStartSettlement>>
{
    /// <summary>
    /// Loose on purpose: each patch run can grow our file by 1 MiB (<c>docs/knowledge-base/update-50/RESULTS.md</c>), so
    /// after many runs the old file is far larger than a clean one. The header check catches a write cut short; this
    /// limit catches a far smaller file whose own header agrees with its length.
    /// </summary>
    private const double WholeLengthShare = 0.5;

    /// <summary>
    /// A game update between the last patch and the clean start changes the list a little. A file cut at 90 % still lists
    /// almost all of it, so the header check, not this one, catches a write cut short.
    /// </summary>
    private const double WholeSubFileShare = 0.9;

    private readonly ICleanStartFiles _files;
    private readonly IDatFileHandler _datFileHandler;
    private readonly ISubFileIterationSnapshotStore _snapshotStore;
    private readonly IValidator<SettleCleanStartCommand> _validator;
    private readonly ILogger<SettleCleanStartCommandHandler> _logger;

    public ValueTask<Result<CleanStartSettlement>> Handle(SettleCleanStartCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        ValidationResult validationResult = _validator.Validate(command);
        if (!validationResult.IsValid)
        {
            return new ValueTask<Result<CleanStartSettlement>>(
                Result.Failure<CleanStartSettlement>(validationResult.ToValidationError(nameof(SettleCleanStartCommand))));
        }

        return new ValueTask<Result<CleanStartSettlement>>(Settle(command));
    }

    public SettleCleanStartCommandHandler(
        ICleanStartFiles files,
        IDatFileHandler datFileHandler,
        ISubFileIterationSnapshotStore snapshotStore,
        IValidator<SettleCleanStartCommand> validator,
        ILogger<SettleCleanStartCommandHandler> logger)
    {
        _files = files;
        _datFileHandler = datFileHandler;
        _snapshotStore = snapshotStore;
        _validator = validator;
        _logger = logger;
    }

    private Result<CleanStartSettlement> Settle(SettleCleanStartCommand command)
    {
        // Every rename and delete of the game file comes after this call, and a rename parts the file from the
        // journal that finishes it. A failure stops nothing here: when no journal can finish the file, a clean start is
        // the only repair, and a patch refuses a file that is not finished (ADR-0085 §3).
        Result finished = _datFileHandler.FinishStoppedWrite(command.DatFilePath);
        if (finished.IsFailure)
        {
            LogStoppedWriteNotFinished(_logger, finished.Error.Message);
        }

        CleanStartFileState state = _files.Inspect(command.DatFilePath);
        if (!state.HasSetAside)
        {
            return Result.Success(CleanStartSettlement.NothingSetAside);
        }

        // An earlier settle kept the new file and could not delete the old one. Only the delete is tried again:
        // the old file back would be Polish with no ledger, so its rows would stay skipped (ADR-0047 §4).
        if (_files.ReadMarks(command.Files).IsClean)
        {
            return DeleteOldFile(command.DatFilePath);
        }

        if (!state.HasGameFile)
        {
            LogNoNewFile(_logger);
            return PutBack(command.DatFilePath);
        }

        // A journal left in the folder decides nothing. A write that had already changed the file was finished above,
        // and one that had not left the file whole. The checks below judge the file (spec 0022, R4(b)).
        if (state.IsGameFileInUse)
        {
            LogNotFinished(_logger);
            return Result.Success(CleanStartSettlement.NotFinished);
        }

        if (FindDamage(command, state) is { } damage)
        {
            LogNewFileBroken(_logger, damage);
            Result deleted = _files.DeleteGameFile(command.DatFilePath);
            return deleted.IsFailure
                ? Result.Failure<CleanStartSettlement>(deleted.Error)
                : PutBack(command.DatFilePath);
        }

        Result reset = _files.ResetPatchState(command.Files);
        if (reset.IsFailure)
        {
            return Result.Failure<CleanStartSettlement>(reset.Error);
        }

        LogSettled(_logger);
        return DeleteOldFile(command.DatFilePath);
    }

    private Result<CleanStartSettlement> DeleteOldFile(string datFilePath)
    {
        Result removed = _files.DeleteSetAside(datFilePath);
        if (removed.IsFailure)
        {
            LogOldFileKept(_logger, removed.Error.Message);
            return Result.Success(CleanStartSettlement.SettledOldFileKept);
        }

        return Result.Success(CleanStartSettlement.Settled);
    }

    private Result<CleanStartSettlement> PutBack(string datFilePath)
    {
        Result putBack = _files.PutBack(datFilePath);
        return putBack.IsFailure
            ? Result.Failure<CleanStartSettlement>(putBack.Error)
            : Result.Success(CleanStartSettlement.PutBack);
    }

    /// <returns>Why the new file is not a whole game file, or <c>null</c> when it is.</returns>
    private string? FindDamage(SettleCleanStartCommand command, CleanStartFileState state)
    {
        if (state.GameFileLength < state.SetAsideLength * WholeLengthShare)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"it holds {state.GameFileLength} bytes, under half of the old file's {state.SetAsideLength}");
        }

        // The launcher records the size before it writes the bytes, and its next start does not repair a file cut short.
        if (state.GameFileRecordedLength is not { } recordedLength)
        {
            return "no DAT header can be read from it";
        }

        if (state.GameFileLength < recordedLength)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"it holds {state.GameFileLength} bytes, but its header records {recordedLength}");
        }

        Result<int> opened = _datFileHandler.Open(command.DatFilePath, DatFileAccess.Read);
        if (opened.IsFailure)
        {
            return $"it cannot be opened read-only: {opened.Error.Message}";
        }

        int textSubFiles;
        try
        {
            textSubFiles = SubFileIterationSnapshot.FromSubfileSizes(_datFileHandler.GetAllSubfileSizes(opened.Value)).Count;
        }
        finally
        {
            _datFileHandler.Close(opened.Value);
        }

        if (textSubFiles == 0)
        {
            return "it lists no text subfile";
        }

        // The snapshot of the last patch is missing for a game the app never patched; the checks above then decide.
        Result<SubFileIterationSnapshot?> lastPatch = _snapshotStore.Read(command.Files.WorkingTranslationFilePath);
        if (lastPatch.IsFailure)
        {
            LogSnapshotUnusable(_logger, lastPatch.Error.Message);
        }

        return lastPatch is { IsSuccess: true, Value: { } snapshot } && textSubFiles < snapshot.Count * WholeSubFileShare
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"it lists {textSubFiles} text subfiles, under 90 % of the {snapshot.Count} of the last patch")
            : null;
    }

    [LoggerMessage(
        EventId = EventIds.CleanStartStoppedWriteNotFinished,
        Level = LogLevel.Warning,
        Message = "Clean start: a stopped write to the game file could not be finished: {Error}")]
    private static partial void LogStoppedWriteNotFinished(ILogger logger, string error);

    [LoggerMessage(
        EventId = EventIds.CleanStartNoNewFile,
        Level = LogLevel.Information,
        Message = "Clean start: the launcher made no new game file, so the old one goes back")]
    private static partial void LogNoNewFile(ILogger logger);

    [LoggerMessage(
        EventId = EventIds.CleanStartNotFinished,
        Level = LogLevel.Information,
        Message = "Clean start: a program still holds the new game file open for writing")]
    private static partial void LogNotFinished(ILogger logger);

    [LoggerMessage(
        EventId = EventIds.CleanStartNewFileBroken,
        Level = LogLevel.Warning,
        Message = "Clean start: the new game file is not whole ({Damage}), so it is deleted and the old one goes back")]
    private static partial void LogNewFileBroken(ILogger logger, string damage);

    [LoggerMessage(
        EventId = EventIds.CleanStartSnapshotUnusable,
        Level = LogLevel.Warning,
        Message = "Clean start: the snapshot of the last patch cannot be read ({Error}), so its count of text subfiles does not judge the new file")]
    private static partial void LogSnapshotUnusable(ILogger logger, string error);

    [LoggerMessage(
        EventId = EventIds.CleanStartOldFileKept,
        Level = LogLevel.Warning,
        Message = "Clean start: the new game file stays, but the old one could not be deleted: {Error}")]
    private static partial void LogOldFileKept(ILogger logger, string error);

    [LoggerMessage(
        EventId = EventIds.CleanStartSettled,
        Level = LogLevel.Information,
        Message = "Clean start: the launcher's new game file stays, and the game's patch state is cleared")]
    private static partial void LogSettled(ILogger logger);
}
