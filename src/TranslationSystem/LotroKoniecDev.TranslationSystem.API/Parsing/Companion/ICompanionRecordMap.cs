using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.ValueObjects;

namespace LotroKoniecDev.TranslationSystem.API.Parsing.Companion;

/// <summary>
/// What is special about one kind of LOTRO Companion file: the name of its record, the name of its category
/// list and the role of each place that holds a text. A place is the path of an attribute inside the record,
/// such as <c>objectives/objective/@text</c>.
/// </summary>
internal interface ICompanionRecordMap
{
    /// <summary>
    /// The name of the file in LOTRO Companion's <c>lore</c> folder.
    /// </summary>
    string FileName { get; }

    string RecordName { get; }

    CatalogKind Kind { get; }

    /// <summary>
    /// The category list whose numbers this kind uses. The same number is another category in another list.
    /// </summary>
    string CategoryListName { get; }

    /// <summary>
    /// <see langword="null"/> when this kind reads no text there.
    /// </summary>
    CatalogTextRole? FindRole(string place);

    /// <summary>
    /// <see langword="true"/> for a place that holds a text we leave out by decision, so it gives no warning.
    /// </summary>
    bool IsLeftOutOnPurpose(string place);
}
