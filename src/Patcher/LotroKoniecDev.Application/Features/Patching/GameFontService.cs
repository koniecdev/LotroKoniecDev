using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.DatFilesServices;
using LotroKoniecDev.Application.Extensions;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Models;
using LotroKoniecDev.Primitives.Enums;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.Application.Features.Patching;

/// <summary>
/// The font step of a launch (ADR-0083 §3 and §5). The game file itself says if there is work to do, so the step
/// keeps no state of its own.
/// </summary>
internal sealed partial class GameFontService : IGameFontService
{
    private readonly IDatFileHandler _datFileHandler;
    private readonly ILogger<GameFontService> _logger;

    public bool ReplaceFonts(string datFilePath)
    {
        bool isGameFileDamaged = false;

        // A run that writes searches twice, and a record that stays as it is needs only one line in the log.
        HashSet<int> loggedFileIds = [];

        try
        {
            // Every open for writing changes the file a little, so the search opens it for reading only. That open is
            // closed before the next one: the library refuses a second open, and the file then stays locked for the
            // launcher until our process ends.
            SearchResult search = SearchReadOnly(datFilePath, loggedFileIds);
            isGameFileDamaged = search.IsGameFileDamaged;

            if (search.Changes.Count > 0)
            {
                WriteChanges(datFilePath, loggedFileIds, ref isGameFileDamaged);
            }
        }
        catch (Exception exception)
        {
            LogStepThrew(_logger, exception);
        }

        return isGameFileDamaged;
    }

    public GameFontService(IDatFileHandler datFileHandler, ILogger<GameFontService> logger)
    {
        _datFileHandler = datFileHandler;
        _logger = logger;
    }

    private SearchResult SearchReadOnly(string datFilePath, HashSet<int> loggedFileIds)
    {
        Result<int> openResult = _datFileHandler.Open(datFilePath, DatFileAccess.Read);
        if (openResult.IsFailure)
        {
            LogCannotRead(_logger, openResult.Error.Message);
            return SearchResult.Nothing;
        }

        try
        {
            return Search(openResult.Value, loggedFileIds);
        }
        finally
        {
            _datFileHandler.Close(openResult.Value);
        }
    }

    /// <param name="isGameFileDamaged">Set at once when it is known, so an exception after it cannot hide it.</param>
    private void WriteChanges(string datFilePath, HashSet<int> loggedFileIds, ref bool isGameFileDamaged)
    {
        Result<int> openResult = _datFileHandler.Open(datFilePath, DatFileAccess.ReadWrite);
        if (openResult.IsFailure)
        {
            LogCannotWrite(_logger, openResult.Error.Message);
            return;
        }

        int handle = openResult.Value;

        try
        {
            // The launcher can replace a record between the two opens. The library copies a record with no check of
            // the buffer's length, so the sizes, and the bytes to change, come from this open.
            SearchResult search = Search(handle, loggedFileIds);
            isGameFileDamaged = search.IsGameFileDamaged;

            if (search.Changes.Count == 0)
            {
                return;
            }

            int replacedCount = 0;

            foreach (FontChange change in search.Changes)
            {
                Result replaceResult = _datFileHandler.ReplaceSubFile(
                    handle: handle,
                    fileId: change.FileId,
                    size: change.Size,
                    data: change.NewData,
                    version: _datFileHandler.GetSubfileVersion(handle, change.FileId),
                    iteration: change.Iteration);

                if (replaceResult.IsSuccess)
                {
                    replacedCount++;
                    continue;
                }

                if (replaceResult.Error == DomainErrors.DatFile.SubFileLost(change.FileId))
                {
                    isGameFileDamaged = true;
                    LogRecordLost(_logger, change.FileId);
                    break;
                }

                LogRecordNotWritten(_logger, change.FileId, replaceResult.Error.Message);
            }

            // Also after a failed write: closing the file would save the rest too, but would not say if that failed.
            Result flushResult = _datFileHandler.Flush(handle);
            if (flushResult.IsFailure)
            {
                LogNotSaved(_logger, flushResult.Error.Message);
                return;
            }

            LogFontsReplaced(_logger, replacedCount, search.Changes.Count);
        }
        finally
        {
            _datFileHandler.Close(handle);
        }
    }

    private SearchResult Search(int handle, HashSet<int> loggedFileIds)
    {
        Dictionary<int, (int Size, int Iteration)> records = _datFileHandler.GetAllSubfileSizes(handle);

        // No real game file is empty, so an empty list is a failed read and says nothing about damage.
        if (records.Count == 0)
        {
            LogNothingListed(_logger);
            return SearchResult.Nothing;
        }

        int[] missingFileIds = GameFontRule.RequiredFileIds.Where(fileId => !records.ContainsKey(fileId)).ToArray();
        if (missingFileIds.Length > 0)
        {
            LogRequiredRecordMissing(_logger, string.Join(", ", missingFileIds.Select(fileId => $"{fileId:X8}")));
            return SearchResult.Damaged;
        }

        List<FontChange> changes = [];

        foreach (int fileId in records.Keys.Where(GameFontRule.CanNameFont).Order())
        {
            (int size, int iteration) = records[fileId];
            Result<byte[]> dataResult = _datFileHandler.GetSubfileData(handle, fileId, size);
            if (dataResult.IsFailure)
            {
                if (loggedFileIds.Add(fileId))
                {
                    LogRecordNotRead(_logger, fileId, dataResult.Error.Message);
                }

                continue;
            }

            GameFontChange change = GameFontRule.Replace(fileId, dataResult.Value, records.ContainsKey);
            if (change.LeftAloneCount > 0 && loggedFileIds.Add(fileId))
            {
                LogNumbersLeftAlone(_logger, change.LeftAloneCount, fileId);
            }

            if (change.NewData is { } newData)
            {
                changes.Add(new FontChange(fileId, size, iteration, newData));
            }
        }

        if (changes.Count == 0)
        {
            LogNothingToReplace(_logger);
        }

        return new SearchResult(IsGameFileDamaged: false, changes);
    }

    [LoggerMessage(EventId = EventIds.FontsCannotRead, Level = LogLevel.Warning, Message = "Fonts: the game file cannot be opened to look for fonts without Polish letters ({Error}). The next launch tries again")]
    private static partial void LogCannotRead(ILogger logger, string error);

    [LoggerMessage(EventId = EventIds.FontsNothingListed, Level = LogLevel.Warning, Message = "Fonts: the game file lists no record, so the read failed. The next launch tries again")]
    private static partial void LogNothingListed(ILogger logger);

    [LoggerMessage(EventId = EventIds.FontsRequiredRecordMissing, Level = LogLevel.Error, Message = "Fonts: the game file is damaged, because it does not hold the record(s) {FileIds}. No font was changed. „Napraw teksty” in the desktop app gives the game a new file")]
    private static partial void LogRequiredRecordMissing(ILogger logger, string fileIds);

    [LoggerMessage(EventId = EventIds.FontsRecordNotRead, Level = LogLevel.Warning, Message = "Fonts: record {FileId:X8} cannot be read, so its fonts stay as they are: {Error}")]
    private static partial void LogRecordNotRead(ILogger logger, int fileId, string error);

    [LoggerMessage(EventId = EventIds.FontsNumbersLeftAlone, Level = LogLevel.Warning, Message = "Fonts: {Count} number(s) of a font without Polish letters stay in record {FileId:X8}, because the game file does not hold the new font, or it is not clear which number is the font")]
    private static partial void LogNumbersLeftAlone(ILogger logger, int count, int fileId);

    [LoggerMessage(EventId = EventIds.FontsNothingToReplace, Level = LogLevel.Information, Message = "Fonts: no number to replace")]
    private static partial void LogNothingToReplace(ILogger logger);

    [LoggerMessage(EventId = EventIds.FontsCannotWrite, Level = LogLevel.Warning, Message = "Fonts: the game file cannot be opened for writing ({Error}), so some texts still have a font without Polish letters. The next launch tries again")]
    private static partial void LogCannotWrite(ILogger logger, string error);

    [LoggerMessage(EventId = EventIds.FontsRecordNotWritten, Level = LogLevel.Warning, Message = "Fonts: record {FileId:X8} was not written, and its old content is still there: {Error}")]
    private static partial void LogRecordNotWritten(ILogger logger, int fileId, string error);

    [LoggerMessage(EventId = EventIds.FontsRecordLost, Level = LogLevel.Error, Message = "Fonts: the game file is damaged, because the write of record {FileId:X8} failed and its old content could not be put back. „Napraw teksty” in the desktop app gives the game a new file")]
    private static partial void LogRecordLost(ILogger logger, int fileId);

    [LoggerMessage(EventId = EventIds.FontsNotSaved, Level = LogLevel.Warning, Message = "Fonts: the change was not saved: {Error} The next launch tries again")]
    private static partial void LogNotSaved(ILogger logger, string error);

    [LoggerMessage(EventId = EventIds.FontsReplaced, Level = LogLevel.Information, Message = "Fonts: {Replaced} of {Found} record(s) now name a font with Polish letters")]
    private static partial void LogFontsReplaced(ILogger logger, int replaced, int found);

    [LoggerMessage(EventId = EventIds.FontsStepThrew, Level = LogLevel.Error, Message = "Fonts: the step failed with an exception. The launch goes on, and the next launch tries again")]
    private static partial void LogStepThrew(ILogger logger, Exception exception);

    private sealed record FontChange(int FileId, int Size, int Iteration, byte[] NewData);

    private sealed record SearchResult(bool IsGameFileDamaged, IReadOnlyList<FontChange> Changes)
    {
        public static readonly SearchResult Nothing = new(IsGameFileDamaged: false, []);

        public static readonly SearchResult Damaged = new(IsGameFileDamaged: true, []);
    }
}
