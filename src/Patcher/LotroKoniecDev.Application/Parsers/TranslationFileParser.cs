using System.Globalization;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Models;

namespace LotroKoniecDev.Application.Parsers;

/// <summary>
/// Reads a translation file in the LOTRO patcher format.
/// </summary>
/// <remarks>
/// The format is <c>file_id||gossip_id||content||args_order||args_id||approved||source_digest</c>.
/// A line starting with # is a comment, and empty lines are ignored. The last field,
/// <c>source_digest</c> (ADR-0047), is optional on read.
/// <see cref="TranslationLineCarver"/> cuts the fields out from both ends of the line (ADR-0042), so
/// the content may hold the separator and may end in any number of <c>|</c>.
/// <see cref="TranslationLineEscaper"/> unescapes the content (ADR-0039), so
/// <see cref="Translation.Content"/> always holds the raw text that goes into the DAT.
/// A line <c>#older||file_id||gossip_id||digest[||digest…]</c> lists the digests of a row's older
/// approved texts (ADR-0047, amendment of 2026-12-19). Released copies skip it as a comment; this one
/// attaches it to its row as <see cref="Translation.OlderDigests"/>.
/// </remarks>
public sealed class TranslationFileParser : ITranslationParser
{
    private const string FieldSeparator = "||";
    private const int MinSeparatorCount = 5;
    private const string AbsentArgs = "NULL";
    private const char ArgsPositionSeparator = '-';
    private const string OlderDigestLinePrefix = "#older||";

    /// <summary>The prefix, the file id, the gossip id and at least one digest.</summary>
    private const int MinOlderDigestLineFieldCount = 4;

    /// <summary>
    /// The same limit the TMS import uses (spec 0006). It only limits how many rejected lines are
    /// quoted back, so a 790k-row file gone bad does not print one warning per row.
    /// <see cref="TranslationFileQuote"/> limits the length of each quote.
    /// </summary>
    private const int MaxCollectedWarnings = 100;

    public Result<TranslationParseResult> ParseFile(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        if (!File.Exists(filePath))
        {
            return Result.Failure<TranslationParseResult>(
                DomainErrors.Translation.FileNotFound(filePath));
        }

        List<Translation> translations = [];
        List<string> warnings = [];
        int rejectedLineCount = 0;
        Dictionary<(int FileId, ulong GossipId), HashSet<string>> olderDigestsByRow = [];
        List<string> olderDigestWarnings = [];
        int brokenOlderDigestLineCount = 0;

        foreach (string line in File.ReadLines(filePath))
        {
            if (line.StartsWith(OlderDigestLinePrefix, StringComparison.Ordinal))
            {
                Result<OlderDigestLine> olderDigestLine = ParseOlderDigestLine(line);

                if (olderDigestLine.IsSuccess)
                {
                    AddOlderDigests(olderDigestsByRow, olderDigestLine.Value);
                    continue;
                }

                brokenOlderDigestLineCount++;

                if (olderDigestWarnings.Count < MaxCollectedWarnings)
                {
                    olderDigestWarnings.Add(olderDigestLine.Error.Message);
                }

                continue;
            }

            if (ShouldSkipLine(line))
            {
                continue;
            }

            Result<Translation> parseResult = ParseLine(line);

            if (parseResult.IsSuccess)
            {
                translations.Add(parseResult.Value);
                continue;
            }

            rejectedLineCount++;

            if (warnings.Count < MaxCollectedWarnings)
            {
                warnings.Add(parseResult.Error.Message);
            }
        }

        AddOverflowEntry(warnings, rejectedLineCount, "rejected lines");
        AddOverflowEntry(olderDigestWarnings, brokenOlderDigestLineCount, "broken #older lines");

        // The digests are attached only after the whole file is read, so a #older line may stand before
        // its row. Sort by FileId and then GossipId, so patching reads the DAT in order.
        List<Translation> sortedTranslations = translations
            .Select(translation => AttachOlderDigests(translation, olderDigestsByRow))
            .OrderBy(t => t.FileId)
            .ThenBy(t => t.GossipId)
            .ToList();

        return Result.Success(new TranslationParseResult(sortedTranslations, warnings, rejectedLineCount)
        {
            OlderDigestWarnings = olderDigestWarnings
        });
    }

    public Result<Translation> ParseLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return Result.Failure<Translation>(
                DomainErrors.Translation.InvalidFormat("Empty line"));
        }

        if (!TranslationLineCarver.TryCarve(line, out CarvedTranslationLine? carved))
        {
            return Result.Failure<Translation>(
                DomainErrors.Translation.InvalidFormat(
                    $"expected at least {MinSeparatorCount} '{FieldSeparator}' separators outside the content, in line '{TranslationFileQuote.Of(line)}'"));
        }

        if (!int.TryParse(carved.FileId, NumberStyles.Integer, CultureInfo.InvariantCulture, out int fileId))
        {
            return Result.Failure<Translation>(
                LineError(line, $"File id '{TranslationFileQuote.Of(carved.FileId)}' is not a valid integer."));
        }

        if (!ulong.TryParse(carved.GossipId, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong gossipId))
        {
            return Result.Failure<Translation>(
                LineError(line, $"Gossip id '{TranslationFileQuote.Of(carved.GossipId)}' is not a valid integer."));
        }

        if (!TryParseArgsArray(carved.ArgsOrder, out int[]? argsOrder))
        {
            return Result.Failure<Translation>(
                LineError(line, DescribeMalformedArgs("args_order", carved.ArgsOrder)));
        }

        if (!TryParseArgsArray(carved.ArgsId, out int[]? argsId))
        {
            return Result.Failure<Translation>(
                LineError(line, DescribeMalformedArgs("args_id", carved.ArgsId)));
        }

        Translation translation = new()
        {
            FileId = fileId,
            GossipId = gossipId,
            Content = TranslationLineEscaper.Unescape(carved.Content),
            ArgsOrder = argsOrder,
            ArgsId = argsId,
            IsApproved = carved.Approved == "1",
            // A missing digest is not a parse error (ADR-0047 §3). Rejecting it would turn a
            // six-column file into NoTranslationsEveryLineRejected, which the launch path reads as
            // RepatchFailed and refuses to start the game on. The write guard skips and reports such
            // rows instead.
            SourceDigest = carved.SourceDigest
        };

        return Result.Success(translation);
    }

    private static bool ShouldSkipLine(string line) =>
        string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#');

    /// <summary>
    /// The line has no content field, only ids and hex digests, so cutting it on the separator is safe.
    /// The carver exists to keep a separator inside content intact (ADR-0042).
    /// </summary>
    private static Result<OlderDigestLine> ParseOlderDigestLine(string line)
    {
        string[] fields = line.Split(FieldSeparator);

        if (fields.Length < MinOlderDigestLineFieldCount)
        {
            return Result.Failure<OlderDigestLine>(
                LineError(line, "A #older line needs a file id, a gossip id and at least one digest."));
        }

        if (!int.TryParse(fields[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int fileId))
        {
            return Result.Failure<OlderDigestLine>(
                LineError(line, $"File id '{TranslationFileQuote.Of(fields[1])}' is not a valid integer."));
        }

        if (!ulong.TryParse(fields[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong gossipId))
        {
            return Result.Failure<OlderDigestLine>(
                LineError(line, $"Gossip id '{TranslationFileQuote.Of(fields[2])}' is not a valid integer."));
        }

        string[] digests = fields[3..];
        string? notADigest = digests.FirstOrDefault(digest => !SourceDigest.IsWireForm(digest));

        if (notADigest is not null)
        {
            return Result.Failure<OlderDigestLine>(
                LineError(
                    line,
                    $"'{TranslationFileQuote.Of(notADigest)}' is not a digest of {SourceDigest.WireLength} hex characters."));
        }

        return Result.Success(new OlderDigestLine(fileId, gossipId, digests));
    }

    /// <summary>
    /// Stored in lower case, the form <see cref="SourceDigest"/> computes, so the write guard can look a
    /// fragment's digest up in the set as it is. Reading accepts upper case for a hand-edited file.
    /// </summary>
    private static void AddOlderDigests(
        Dictionary<(int FileId, ulong GossipId), HashSet<string>> olderDigestsByRow,
        OlderDigestLine olderDigestLine)
    {
        (int, ulong) key = (olderDigestLine.FileId, olderDigestLine.GossipId);

        if (!olderDigestsByRow.TryGetValue(key, out HashSet<string>? digests))
        {
            digests = new HashSet<string>(StringComparer.Ordinal);
            olderDigestsByRow[key] = digests;
        }

        foreach (string digest in olderDigestLine.Digests)
        {
            digests.Add(digest.ToLowerInvariant());
        }
    }

    private static Translation AttachOlderDigests(
        Translation translation,
        Dictionary<(int FileId, ulong GossipId), HashSet<string>> olderDigestsByRow) =>
        olderDigestsByRow.TryGetValue((translation.FileId, translation.GossipId), out HashSet<string>? digests)
            ? new Translation
            {
                FileId = translation.FileId,
                GossipId = translation.GossipId,
                Content = translation.Content,
                ArgsOrder = translation.ArgsOrder,
                ArgsId = translation.ArgsId,
                IsApproved = translation.IsApproved,
                SourceDigest = translation.SourceDigest,
                OlderDigests = digests
            }
            : translation;

    private static void AddOverflowEntry(List<string> warnings, int totalCount, string what)
    {
        int quotedCount = warnings.Count;
        if (totalCount > quotedCount)
        {
            warnings.Add($"... and {totalCount - quotedCount} more {what} (only the first {MaxCollectedWarnings} are listed).");
        }
    }

    /// <summary>
    /// Reads an argument column such as "1-2-3" into 0-indexed integers. An absent column
    /// (<c>NULL</c>, empty or blank) gives <see langword="null"/> arguments. Anything else that is not
    /// ASCII decimal numbers separated by <c>-</c> fails, so the caller rejects and reports the row
    /// instead of patching it without its argument order (ADR-0042). Whether the positions fit is
    /// checked later in <c>Fragment.TryReorderArgRefs</c>, the only place that knows the count.
    /// </summary>
    private static bool TryParseArgsArray(string value, out int[]? args)
    {
        args = null;

        if (string.IsNullOrWhiteSpace(value) ||
            value.Equals(AbsentArgs, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string[] positions = value.Split(ArgsPositionSeparator);
        int[] parsed = new int[positions.Length];

        for (int index = 0; index < positions.Length; index++)
        {
            // NumberStyles.None: no sign, because '-' is the separator, no spaces, ASCII digits only.
            // A number too large for an int fails here as well.
            if (!int.TryParse(positions[index], NumberStyles.None, CultureInfo.InvariantCulture, out int position))
            {
                return false;
            }

            parsed[index] = position - 1;
        }

        args = parsed;
        return true;
    }

    /// <summary>
    /// Only the line is quoted here. A reason that holds a value of the line quotes it itself, so a long value
    /// never cuts off the explanation behind it.
    /// </summary>
    private static Error LineError(string line, string reason) =>
        DomainErrors.Translation.ParseError(TranslationFileQuote.Of(line), reason);

    private static string DescribeMalformedArgs(string column, string value)
        => $"The {column} column '{TranslationFileQuote.Of(value)}' is neither NULL nor a '-' separated list of integers.";

    private sealed record OlderDigestLine(int FileId, ulong GossipId, IReadOnlyList<string> Digests);
}
