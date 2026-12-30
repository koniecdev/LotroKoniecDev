using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Entities;

namespace LotroKoniecDev.TranslationSystem.API.Parsing.Companion;

/// <summary>
/// Collects what one read finds wrong: of one file with records, or of the two files of a category list.
/// </summary>
internal sealed class CompanionParseReport
{
    /// <summary>
    /// One error already refuses the file. This only caps what is collected for the message, like the
    /// text import does.
    /// </summary>
    internal const int MaxCollectedErrors = 100;

    internal const int MaxUnknownPlaces = 100;

    private readonly List<CompanionParseError> _errors = [];
    private readonly OrderedDictionary<string, CompanionParseWarning> _leftOutRecords = [];
    private readonly OrderedDictionary<string, CompanionParseWarning> _categoriesWithoutName = [];
    private readonly OrderedDictionary<string, CompanionParseWarning> _unknownPlaces = [];

    public IReadOnlyList<CompanionParseError> Errors => _errors;

    public bool IsFull => _errors.Count >= MaxCollectedErrors;

    public void AddError(CompanionParseError error)
    {
        if (!IsFull)
        {
            _errors.Add(error);
        }
    }

    public void CountRecordWithoutTexts(int did) =>
        Count(_leftOutRecords, new CompanionParseWarning(
            CatalogImportWarningCodes.RecordWithoutTexts, "A record with no texts was left out.", 1, did));

    public void CountRecordWithoutName(int did) =>
        Count(_leftOutRecords, new CompanionParseWarning(
            CatalogImportWarningCodes.RecordWithoutName, "A record with no name was left out.", 1, did));

    public void CountCategoryWithoutName(int did) =>
        Count(_categoriesWithoutName, new CompanionParseWarning(
            CatalogImportWarningCodes.CategoryWithoutName,
            "A category kept its number, because its list gives no English name for it.",
            1,
            did));

    public void CountTextInUnknownPlace(string place, int did)
    {
        string message = $"Text at '{place}' was not read, because this place is unknown.";

        // A broken file can hold a million different places, so the ones above the cap are not even kept.
        if (_unknownPlaces.Count < MaxUnknownPlaces || _unknownPlaces.ContainsKey(message))
        {
            Count(_unknownPlaces, new CompanionParseWarning(
                CatalogImportWarningCodes.TextInUnknownPlace, message, 1, did, place));
        }
    }

    public CompanionParseResult ToResult(IReadOnlyList<CatalogEntry> entries) =>
        _errors.Count > 0
            ? CompanionParseResult.Rejected(_errors)
            : CompanionParseResult.Parsed(
                entries, [.. _leftOutRecords.Values, .. _categoriesWithoutName.Values, .. _unknownPlaces.Values]);

    private static void Count(OrderedDictionary<string, CompanionParseWarning> warnings, CompanionParseWarning first)
    {
        warnings[first.Message] = warnings.TryGetValue(first.Message, out CompanionParseWarning? warning)
            ? warning with { Count = warning.Count + 1 }
            : first;
    }
}
