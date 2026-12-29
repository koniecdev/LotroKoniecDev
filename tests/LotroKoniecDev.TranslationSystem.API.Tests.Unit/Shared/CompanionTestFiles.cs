using LotroKoniecDev.TranslationSystem.API.Parsing.Companion;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Entities;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared;

/// <summary>
/// Opens the files in <c>TestData/companion</c>, which are cut from the real LOTRO Companion data and keep its
/// folders, and shows a parsed entry in a short form.
/// </summary>
internal static class CompanionTestFiles
{
    public static FileStream Open(string path) =>
        File.OpenRead(Path.Combine([AppContext.BaseDirectory, "TestData", "companion", .. path.Split('/')]));

    public static async Task<CompanionCategoryList> ReadCategoryListAsync(string listName)
    {
        await using FileStream list = Open(CompanionCategoryListReader.ListPathOf(listName));
        await using FileStream labels = Open(CompanionCategoryListReader.LabelsPathOf(listName));

        CompanionCategoryListResult result =
            await CompanionCategoryListReader.ReadAsync(listName, list, labels, CancellationToken.None);

        return result.List ?? throw new InvalidOperationException($"The fixture of {listName} was refused.");
    }

    public static CatalogEntry EntryOf(CompanionParseResult result, int did) =>
        result.Entries.Single(entry => entry.Did.Value == did);

    public static IReadOnlyList<string> TextsOf(CatalogEntry entry) =>
        [.. entry.TextSlots.Select(slot => $"{slot.Role} {slot.ObjectiveIndex?.ToString() ?? "-"} {slot.FragmentKey}")];
}
