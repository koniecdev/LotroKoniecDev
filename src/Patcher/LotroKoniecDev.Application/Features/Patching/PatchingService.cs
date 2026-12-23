using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.DatFilesServices;
using LotroKoniecDev.Application.Extensions;
using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Models;
using LotroKoniecDev.Primitives.Constants;
using LotroKoniecDev.Primitives.Enums;

namespace LotroKoniecDev.Application.Features.Patching;

/// <summary>
/// Writes approved translations into the DAT, one fragment at a time. Every row passes the source
/// guard of ADR-0047 first, so old Polish never lands on English that has changed.
/// </summary>
/// <remarks>
/// Every successful run ends by saving the DAT's iteration snapshot, here and not in the callers, so
/// no path that patches can forget it (spec 0012 Tier 0, "Built" note).
/// </remarks>
internal sealed class PatchingService : IPatchingService
{
    private const int ProgressReportInterval = 1000;

    private readonly IDatFileHandler _datFileHandler;
    private readonly ITranslationParser _translationParser;
    private readonly ITranslationLedger _translationLedger;
    private readonly ISubFileIterationSnapshotStore _snapshotStore;
    private readonly IWriteAccessChecker _writeAccessChecker;

    public PatchingService(
        IDatFileHandler datFileHandler,
        ITranslationParser translationParser,
        ITranslationLedger translationLedger,
        ISubFileIterationSnapshotStore snapshotStore,
        IWriteAccessChecker writeAccessChecker)
    {
        _datFileHandler = datFileHandler;
        _translationParser = translationParser;
        _translationLedger = translationLedger;
        _snapshotStore = snapshotStore;
        _writeAccessChecker = writeAccessChecker;
    }

    public Result<PatchSummaryResponse> ApplyTranslations(
        string translationsPath,
        string datFilePath,
        IProgress<OperationProgress>? progress = null)
    {
        Result<TranslationParseResult> translationParseResult =
            _translationParser.ParseFile(translationsPath);

        if (translationParseResult.IsFailure)
        {
            return Result.Failure<PatchSummaryResponse>(translationParseResult.Error);
        }

        IReadOnlyList<Translation> translations = translationParseResult.Value.Translations;

        // A line the parser rejected is always reported (ADR-0042), together with the per-fragment
        // warnings.
        IReadOnlyList<string> parseWarnings = translationParseResult.Value.Warnings;

        if (translations.Count == 0)
        {
            // The warning list is printed only after a successful patch, so the reason must travel
            // inside the error (ADR-0042).
            return Result.Failure<PatchSummaryResponse>(
                translationParseResult.Value.RejectedLineCount > 0
                    ? DomainErrors.Translation.NoTranslationsEveryLineRejected(
                        translationParseResult.Value.RejectedLineCount,
                        parseWarnings[0])
                    : DomainErrors.Translation.NoTranslations);
        }

        Result<int> datFileOpenResult = _datFileHandler.Open(datFilePath, DatFileAccess.ReadWrite);

        if (datFileOpenResult.IsFailure)
        {
            return Result.Failure<PatchSummaryResponse>(ExplainOpenFailure(datFileOpenResult.Error, datFilePath));
        }

        int datFileHandle = datFileOpenResult.Value;

        bool flushTried = false;

        try
        {
            Dictionary<int, (int Size, int Iteration)> fileSizes = _datFileHandler.GetAllSubfileSizes(datFileHandle);

            // A broken #older line rejects no row, so its warnings come after the rejected lines' ones.
            List<string> warnings = [.. parseWarnings, .. translationParseResult.Value.OlderDigestWarnings];
            int appliedCount = 0;
            int skippedCount = 0;

            int currentFileId = -1;
            SubFile? currentSubFile = null;

            // Rows placed in the subfile in memory. The write of that subfile decides if they count as
            // applied or as skipped (#1651).
            int rowsAwaitingWrite = 0;

            // Rows that passed every check, written or not yet. It drives the progress reports, which
            // must not wait for a write.
            int acceptedCount = 0;

            // What this patcher wrote before, and what it writes now. The set read from disk is
            // updated, never rebuilt (ITranslationLedger, ADR-0047 §4).
            Dictionary<LedgerKey, string> ledgerEntries = new(_translationLedger.Read(translationsPath));
            Dictionary<LedgerKey, string> pendingLedgerEntries = [];
            bool ledgerChanged = false;

            PatchWarnings rowWarnings = new();
            PatchWarnings.Category fileNotInDat = new(
                rowWarnings,
                (rows, files) => $"{rows} row(s) name {files} file(s) the DAT does not hold, so they were not written.");
            PatchWarnings.Category notATextFile = new(
                rowWarnings,
                (rows, files) => $"{rows} row(s) name {files} file(s) that hold no game text, so they were not written.");
            PatchWarnings.Category pieceTooLong = new(
                rowWarnings,
                (rows, _) => $"{rows} row(s) hold a text piece longer than the DAT format allows, so they were not "
                    + "written (ADR-0043).");
            PatchWarnings.Category unsupportedCharacters = new(
                rowWarnings,
                (rows, _) => $"{rows} row(s) were left untouched because their text holds a character that no text of "
                    + "the game uses (ADR-0043).");
            PatchWarnings.Category missingSourceDigest = new(
                rowWarnings,
                (rows, _) => $"{rows} row(s) carry no source_digest column, so nothing could be verified against the DAT "
                    + "and none of them was written. Re-download the translation file (ADR-0047).");
            PatchWarnings.Category fileNotLoaded = new(
                rowWarnings,
                (rows, files) => $"{rows} row(s) in {files} file(s) were not written, because the patcher could not load "
                    + "those files, or could not have written them back unchanged.");
            PatchWarnings.Category fragmentNotFound = new(
                rowWarnings,
                (rows, _) => $"{rows} row(s) name a fragment that their file in the DAT does not hold, so they were not "
                    + "written.");
            PatchWarnings.Category sourceMoved = new(
                rowWarnings,
                (rows, _) => $"{rows} row(s) were left untouched because the DAT no longer holds the English they were "
                    + "translated from (source moved). The game shows its own text for them until the "
                    + "translation is updated.");
            PatchWarnings.Category wrongPieceCount = new(
                rowWarnings,
                (rows, _) => $"{rows} row(s) were not written, because their {DatFileConstants.PieceSeparator} markers do "
                    + "not match the English in the DAT.");
            PatchWarnings.Category argsOrderNotFitting = new(
                rowWarnings,
                (rows, _) => $"{rows} row(s) have an argument order that does not fit the text in the DAT.");
            PatchWarnings.Category fileNotWritten = new(
                rowWarnings,
                (files, _) => $"{files} file(s) could not be written to the DAT.");

            // A row reaches the DAT only when its whole subfile is written back, so its ledger entry
            // waits until then and is dropped when the write fails (ADR-0047 §4). A failed write is only a
            // warning, because the old text stays. The result fails only when the old text is lost too.
            Result WriteCurrentSubFile()
            {
                // A subfile where the guard refused every row still holds what the launcher put
                // there, so writing it back would change the archive for nothing. On update day that
                // is most of them, and "skipped" must mean "wrote nothing".
                if (rowsAwaitingWrite == 0)
                {
                    pendingLedgerEntries.Clear();
                    return Result.Success();
                }

                (int size, int iteration) = fileSizes[currentFileId];
                Result replaceResult = _datFileHandler.ReplaceSubFile(
                    handle: datFileHandle,
                    fileId: currentFileId,
                    size: size,
                    data: currentSubFile!.Serialize(),
                    version: currentSubFile.Version,
                    iteration: iteration);

                if (replaceResult.IsFailure)
                {
                    if (replaceResult.Error == DomainErrors.DatFile.SubFileLost(currentFileId))
                    {
                        return replaceResult;
                    }

                    fileNotWritten.Add(replaceResult.Error.Message);
                    skippedCount += rowsAwaitingWrite;
                }
                else
                {
                    appliedCount += rowsAwaitingWrite;

                    foreach ((LedgerKey key, string digest) in pendingLedgerEntries)
                    {
                        ledgerChanged |= !ledgerEntries.TryGetValue(key, out string? recorded)
                            || !string.Equals(recorded, digest, StringComparison.Ordinal);
                        ledgerEntries[key] = digest;
                    }
                }

                pendingLedgerEntries.Clear();
                rowsAwaitingWrite = 0;
                return Result.Success();
            }

            foreach (Translation translation in translations)
            {
                if (!translation.IsApproved)
                {
                    skippedCount++;
                    continue;
                }

                if (!fileSizes.ContainsKey(translation.FileId))
                {
                    fileNotInDat.AddForFile(translation.FileId, $"File {translation.FileId} not found in DAT archive");
                    skippedCount++;
                    continue;
                }

                if (!SubFile.IsTextFile(translation.FileId))
                {
                    notATextFile.AddForFile(translation.FileId, $"File {translation.FileId} is not a text file");
                    skippedCount++;
                    continue;
                }

                // Checked before a subfile is loaded, while a row that cannot be written is still only
                // a row (ADR-0043). Only a hand-edited or hostile file has one: the TMS limits the
                // text at the API.
                string[] pieces = translation.GetPieces();

                if (!pieces.All(Fragment.IsWritablePiece))
                {
                    pieceTooLong.Add(
                        $"Fragment {translation.GossipId} in file {translation.FileId} has a text piece of "
                        + $"{pieces.Max(piece => piece.Length)} characters, above the "
                        + $"{DatFileConstants.MaxTextPieceLength} the DAT format allows");
                    skippedCount++;
                    continue;
                }

                // Such a character has no visible form, so the warning names its code point.
                if (translation.FindUnsupportedCharacter() is { } unsupported)
                {
                    unsupportedCharacters.Add(
                        $"Fragment {translation.GossipId} in file {translation.FileId} holds the character "
                        + $"U+{(int)unsupported:X4}, which no text of the game uses, so it was not written");
                    skippedCount++;
                    continue;
                }

                // Also checked before a subfile is loaded: a six-column file cannot be patched at all
                // (ADR-0047 §3), and deciding it here saves a subfile load for each of about 800k rows.
                if (translation.SourceDigest is null)
                {
                    missingSourceDigest.Add(
                        $"Fragment {translation.GossipId} in file {translation.FileId}: no source digest — "
                        + "the row cannot be verified against the English the DAT holds, so it was not written");
                    skippedCount++;
                    continue;
                }

                if (translation.FileId != currentFileId)
                {
                    if (currentSubFile is not null && currentFileId != -1)
                    {
                        Result writeResult = WriteCurrentSubFile();

                        if (writeResult.IsFailure)
                        {
                            return Result.Failure<PatchSummaryResponse>(writeResult.Error);
                        }
                    }

                    (int size, int _) = fileSizes[translation.FileId];
                    Result<SubFile> loadResult = _datFileHandler.LoadSubFile(
                        handle: datFileHandle,
                        fileId: translation.FileId,
                        size: size,
                        loadVersion: true);

                    if (loadResult.IsFailure)
                    {
                        fileNotLoaded.AddForFile(translation.FileId, loadResult.Error.Message);
                        currentSubFile = null;
                        currentFileId = -1;
                        skippedCount++;
                        continue;
                    }

                    currentSubFile = loadResult.Value;
                    currentFileId = translation.FileId;
                }

                if (currentSubFile is null)
                {
                    continue;
                }

                if (currentSubFile.TryGetFragment(translation.FragmentId, out Fragment? fragment)
                    && fragment is not null)
                {
                    LedgerKey ledgerKey = new(translation.FileId, translation.GossipId);

                    // What the fragment holds now, and what it would hold after the write. Both are in
                    // the export form the digest is defined over (ADR-0047 §3).
                    string currentDigest = SourceDigest.ForFragment(fragment);
                    string writtenDigest = SourceDigest.ForExportForm(translation.Content, fragment.ArgRefs.Count);

                    bool admitted =
                        // (a) the English this translation was made for, untouched or put back by the
                        //     launcher (the repair paths).
                        SourceDigest.Matches(currentDigest, translation.SourceDigest)
                        // (b) what this patcher last wrote there, so a newer translation of the same
                        //     English can land on a fragment that already holds Polish. Pending
                        //     entries of the subfile in memory count too: a hand-made file can list a
                        //     key twice, and the second row must see the first row's write.
                        || (pendingLedgerEntries.TryGetValue(ledgerKey, out string? recordedDigest)
                                || ledgerEntries.TryGetValue(ledgerKey, out recordedDigest))
                            && SourceDigest.Matches(currentDigest, recordedDigest)
                        // (c) what this row would write. The write changes nothing, only our own patch
                        //     could have put that text there, and it fills the ledger back in. This is
                        //     how a DAT patched before the ledger existed catches up.
                        || string.Equals(currentDigest, writtenDigest, StringComparison.Ordinal)
                        // (d) an older approved text of this row that the server lists. Another copy of
                        //     the patcher wrote it, so this copy's ledger does not know it (ADR-0047,
                        //     amendment of 2026-12-19). Both sides are lower case, so a set lookup is enough.
                        || translation.OlderDigests.Contains(currentDigest);

                    if (!admitted)
                    {
                        // The English changed under us. Skipping writes nothing: the launcher already
                        // put the current English there, and old Polish would describe the old game
                        // (ADR-0047: English is a worse session, wrong Polish is a broken one).
                        sourceMoved.Add(
                            $"Fragment {translation.GossipId} in file {translation.FileId}: source moved — "
                            + "the DAT no longer holds the English this translation was made for, so it was left untouched");
                        skippedCount++;
                        continue;
                    }

                    // After the source guard: when the English moved, its argument count may have moved
                    // with it, and "source moved" is then the real reason.
                    if (!fragment.FitsPieceCount(pieces.Length))
                    {
                        wrongPieceCount.Add(
                            $"Fragment {translation.GossipId} in file {translation.FileId} has {pieces.Length} text "
                            + $"piece(s), but the fragment has {fragment.ArgRefs.Count} argument(s) and needs "
                            + $"{fragment.ArgRefs.Count + 1}: the {DatFileConstants.PieceSeparator} markers in the "
                            + "translation do not match the English, so it was not written");
                        skippedCount++;
                        continue;
                    }

                    fragment.Pieces = [.. pieces];
                    rowsAwaitingWrite++;
                    pendingLedgerEntries[ledgerKey] = writtenDigest;

                    if (translation.ArgsOrder is not null && fragment.HasArguments)
                    {
                        if (!fragment.TryReorderArgRefs(translation.ArgsOrder))
                        {
                            argsOrderNotFitting.Add(
                                $"ArgRefs reorder failed for fragment {translation.GossipId} in file {translation.FileId}");
                        }
                    }

                    acceptedCount++;

                    if (acceptedCount % ProgressReportInterval == 0)
                    {
                        progress?.Report(new OperationProgress(acceptedCount, translations.Count));
                    }
                }
                else
                {
                    fragmentNotFound.Add($"Fragment {translation.GossipId} not found in file {translation.FileId}");
                    skippedCount++;
                }
            }

            if (currentSubFile is not null && currentFileId != -1)
            {
                Result lastWriteResult = WriteCurrentSubFile();

                if (lastWriteResult.IsFailure)
                {
                    return Result.Failure<PatchSummaryResponse>(lastWriteResult.Error);
                }
            }

            rowWarnings.AddTo(warnings);

            // The DAT hits the disk before the ledger and the snapshot say what it holds. If the
            // process died in between, the ledger would describe writes the DAT never got. A failed save
            // records nothing, so the next launch writes again (ADR-0085 §4).
            Result flushResult = _datFileHandler.Flush(datFileHandle);
            flushTried = true;

            if (flushResult.IsFailure)
            {
                return Result.Failure<PatchSummaryResponse>(flushResult.Error);
            }

            // Read again after the writes. Our patch keeps every iteration (E5, E7), but if a write
            // ever moved one, the old list would report that subfile as replaced on every launch. The
            // read comes before the ledger save: if it threw, `patch` would restore its backup under a
            // ledger that describes the writes it undid. A subfile that failed to load or write above
            // does not stop the save (spec 0012 Tier 0).
            SubFileIterationSnapshot snapshot =
                SubFileIterationSnapshot.FromSubfileSizes(_datFileHandler.GetAllSubfileSizes(datFileHandle));

            if (ledgerChanged)
            {
                Result ledgerSaveResult = _translationLedger.Save(translationsPath, ledgerEntries);

                if (ledgerSaveResult.IsFailure)
                {
                    // The ledger is a hint: a missing entry patches too little rather than hiding a
                    // change. Never fatal, because the DAT is already written.
                    warnings.Add(ledgerSaveResult.Error.Message);
                }
            }

            if (snapshot.Count == 0)
            {
                // A DAT that lists no text subfile after we patched it is a failed read. Saving it would
                // replace a good snapshot with one that can never detect anything.
                warnings.Add(
                    "The DAT listed no text subfile after the patch, so the iteration snapshot was not saved. "
                    + "The next launch compares the DAT with the snapshot of the patch before this one.");
            }
            else
            {
                Result snapshotSaveResult = _snapshotStore.Save(translationsPath, snapshot);

                if (snapshotSaveResult.IsFailure)
                {
                    // Not fatal either: the DAT is already written. The old snapshot stays, so the next
                    // launch may repair once more, and that repair passes the same guard.
                    warnings.Add(snapshotSaveResult.Error.Message);
                }
            }

            PatchSummaryResponse summary = new(
                translations.Count,
                appliedCount,
                skippedCount,
                warnings,
                sourceMoved.Count,
                missingSourceDigest.Count);

            return Result.Success(summary);
        }
        finally
        {
            // Only for a run that ended before its own flush. That run has already failed, so the result
            // changes nothing. After a failed flush the close tries the save once more by itself.
            if (!flushTried)
            {
                _datFileHandler.Flush(datFileHandle);
            }

            _datFileHandler.Close(datFileHandle);
        }
    }

    /// <summary>
    /// A native refusal comes back with no reason. This is the one read-write open, so asking the
    /// file why it refuses a write gives patch, launch's re-patch and its repair the same answer
    /// (#1248). A stopped write that could not be finished is asked too, because the same refusal can be
    /// behind it. A missing library or an exception already carries its own reason, so it stays.
    /// </summary>
    private Error ExplainOpenFailure(Error openError, string datFilePath)
    {
        if (openError != DomainErrors.DatFile.CannotOpen(datFilePath)
            && openError != DomainErrors.DatFile.StoppedWriteNotFinished(datFilePath))
        {
            return openError;
        }

        Result fileRefusal = _writeAccessChecker.CheckFile(datFilePath).ToResult(datFilePath);

        return fileRefusal.IsFailure ? fileRefusal.Error : openError;
    }
}
