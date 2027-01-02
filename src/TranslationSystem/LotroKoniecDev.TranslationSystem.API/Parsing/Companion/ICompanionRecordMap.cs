using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.ValueObjects;

namespace LotroKoniecDev.TranslationSystem.API.Parsing.Companion;

/// <summary>
/// What is special about one kind of LOTRO Companion file: the name of its record and of its attributes, the name of
/// its category list and the role of each place that holds a text. A place is the path of an attribute inside the
/// record, such as <c>objectives/objective/@text</c>.
/// </summary>
internal interface ICompanionRecordMap
{
    /// <summary>
    /// The name of the file, without a folder. LOTRO Companion keeps it in <c>lore</c>, and the items in a repository
    /// of their own.
    /// </summary>
    string FileName { get; }

    string RecordName { get; }

    CatalogKind Kind { get; }

    string IdAttribute { get; }

    string NameAttribute { get; }

    string CategoryAttribute { get; }

    /// <summary>
    /// The category list whose numbers this kind uses. The same number is another category in another list.
    /// </summary>
    string CategoryListName { get; }

    /// <summary>
    /// The number that means "no category" in this kind. <see langword="null"/> when every number is a category: the
    /// same 0 is a real one in other lists.
    /// </summary>
    string? NoCategoryNumber { get; }

    /// <summary>
    /// Set for a kind whose records do not name their own name text: the GossipId that the game gives every name
    /// (<see cref="CompanionFoundNames"/>).
    /// </summary>
    long? NameGossipId { get; }

    /// <summary>
    /// <see langword="null"/> when this kind reads no text there.
    /// </summary>
    /// <param name="value">What the place holds, never blank.</param>
    CatalogTextRole? FindRole(string place, string value);

    /// <summary>
    /// <see langword="true"/> for a place that holds a text we leave out by decision, so it gives no warning.
    /// </summary>
    bool IsLeftOutOnPurpose(string place);
}
