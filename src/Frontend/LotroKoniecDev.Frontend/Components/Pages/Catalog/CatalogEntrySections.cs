using System.Globalization;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;

namespace LotroKoniecDev.Frontend.Components.Pages.Catalog;

/// <summary>
/// The texts of an entry as its page shows them: in the order of the quest, under a heading per step. Kept out of
/// the razor file so the order can be unit-tested without rendering.
/// </summary>
internal sealed record CatalogEntrySections
{
    /// <summary>The texts we do not have are here too. A section is never empty.</summary>
    public IReadOnlyList<CatalogEntrySection> ToTranslate { get; }

    /// <summary>The texts in no counter, such as developer notes (#1421). Nobody can save Polish into them.</summary>
    public IReadOnlyList<CatalogTextSlotResponse> NothingToTranslate { get; }

    /// <summary>
    /// Every text, section after section, for the walk through the entry in the editor (#371). A text the page folds at
    /// its end stands in its own section here: an import can fold the text a translator has open, and the walk goes on
    /// from its place in the quest.
    /// </summary>
    public IReadOnlyList<CatalogTextSlotResponse> AllInOrder { get; }

    public static CatalogEntrySections From(IReadOnlyList<CatalogTextSlotResponse> slots)
    {
        ArgumentNullException.ThrowIfNull(slots);

        List<(string Heading, CatalogTextSlotResponse Slot)> placed = [];
        bool pastAStep = false;
        foreach (CatalogTextSlotResponse slot in slots)
        {
            pastAStep |= slot.ObjectiveIndex is not null;
            placed.Add((HeadingOf(slot, pastAStep), slot));
        }

        List<IGrouping<string, CatalogTextSlotResponse>> sections =
            [.. placed.GroupBy(text => text.Heading, text => text.Slot)];

        return new CatalogEntrySections(
            [
                .. sections
                    .Select(section => new CatalogEntrySection(
                        section.Key, [.. section.Where(slot => !HasNothingToTranslate(slot))]))
                    .Where(section => section.Slots.Count > 0)
            ],
            [.. slots.Where(HasNothingToTranslate)],
            [.. sections.SelectMany(section => section)]);
    }

    private CatalogEntrySections(
        IReadOnlyList<CatalogEntrySection> toTranslate,
        IReadOnlyList<CatalogTextSlotResponse> nothingToTranslate,
        IReadOnlyList<CatalogTextSlotResponse> allInOrder)
    {
        ToTranslate = toTranslate;
        NothingToTranslate = nothingToTranslate;
        AllInOrder = allInOrder;
    }

    /// <summary>
    /// A text with no step stands before the first one, like the description, or after the last one, like the
    /// comment on a finished quest.
    /// </summary>
    private static string HeadingOf(CatalogTextSlotResponse slot, bool pastAStep) => slot switch
    {
        { Role: CatalogTextRoleDisplay.Other } => "Pozostałe teksty",
        { ObjectiveIndex: { } step } => string.Create(CultureInfo.InvariantCulture, $"Krok {step}"),
        _ => pastAStep ? "Po krokach" : "Ogólne"
    };

    private static bool HasNothingToTranslate(CatalogTextSlotResponse slot) =>
        slot.Translation?.Status is TranslationStatus.NothingToTranslate;
}
