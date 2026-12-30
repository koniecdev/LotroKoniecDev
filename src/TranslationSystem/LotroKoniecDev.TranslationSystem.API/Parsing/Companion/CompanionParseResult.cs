using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Entities;

namespace LotroKoniecDev.TranslationSystem.API.Parsing.Companion;

/// <summary>
/// <see cref="LineNumber"/> is the line where the record or the category label starts, or the line where the XML
/// breaks. <see cref="Did"/> is <see langword="null"/> when the record has no usable id, for broken XML, and for
/// every error of a category list.
/// </summary>
internal sealed record CompanionParseError(int LineNumber, int? Did, string Message);

/// <summary>
/// Something the parser left out, or a category that kept its number, with how often it happened and the DID of
/// the first record.
/// </summary>
/// <param name="Code">One of <see cref="CatalogImportWarningCodes"/>.</param>
/// <param name="UnknownPlace">Only for <see cref="CatalogImportWarningCodes.TextInUnknownPlace"/>.</param>
internal sealed record CompanionParseWarning(
    string Code,
    string Message,
    int Count,
    int FirstDid,
    string? UnknownPlace = null);

/// <summary>
/// One LOTRO Companion file: all of its entries, or the errors that refuse the whole file, never both
/// (spec 0008). A file with no records gives no entries and no errors.
/// </summary>
internal sealed class CompanionParseResult
{
    public IReadOnlyList<CatalogEntry> Entries { get; }
    public IReadOnlyList<CompanionParseWarning> Warnings { get; }
    public IReadOnlyList<CompanionParseError> Errors { get; }

    public bool IsRejected => Errors.Count > 0;

    public static CompanionParseResult Parsed(
        IReadOnlyList<CatalogEntry> entries,
        IReadOnlyList<CompanionParseWarning> warnings) => new(entries, warnings, []);

    public static CompanionParseResult Rejected(IReadOnlyList<CompanionParseError> errors)
    {
        ArgumentOutOfRangeException.ThrowIfZero(errors.Count);

        return new CompanionParseResult([], [], errors);
    }

    private CompanionParseResult(
        IReadOnlyList<CatalogEntry> entries,
        IReadOnlyList<CompanionParseWarning> warnings,
        IReadOnlyList<CompanionParseError> errors)
    {
        Entries = entries;
        Warnings = warnings;
        Errors = errors;
    }
}
