using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.ValueObjects;

namespace LotroKoniecDev.TranslationSystem.API.Parsing.Companion;

/// <summary>
/// The English names of the category numbers of one kind. Quests and deeds use the same numbers for different
/// categories, so a list carries its name, and the parser takes only the list that its kind names.
/// </summary>
internal sealed class CompanionCategoryList
{
    private readonly IReadOnlyDictionary<string, CatalogEntryCategory> _categoriesByCode;

    public string Name { get; }

    /// <summary>
    /// <see langword="null"/> when the list gives no English name for the code.
    /// </summary>
    public CatalogEntryCategory? Find(string code) => _categoriesByCode.GetValueOrDefault(code);

    public CompanionCategoryList(string name, IReadOnlyDictionary<string, CatalogEntryCategory> categoriesByCode)
    {
        Name = name;
        _categoriesByCode = categoriesByCode;
    }
}
