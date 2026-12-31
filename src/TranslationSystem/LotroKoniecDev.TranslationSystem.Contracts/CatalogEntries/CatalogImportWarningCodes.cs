namespace LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;

/// <summary>
/// The codes of <see cref="CatalogImportWarning.Code"/>. The website has the Polish text of each one, in
/// <c>CatalogImportWarningDisplay</c>.
/// </summary>
public static class CatalogImportWarningCodes
{
    /// <summary>Records with no texts were left out.</summary>
    public const string RecordWithoutTexts = "CatalogImport.RecordWithoutTexts";

    /// <summary>Records with no name were left out.</summary>
    public const string RecordWithoutName = "CatalogImport.RecordWithoutName";

    /// <summary>The category list has no English name for a category, so the category kept its number.</summary>
    public const string CategoryWithoutName = "CatalogImport.CategoryWithoutName";

    /// <summary>Texts at a place the parser does not know were not read.</summary>
    public const string TextInUnknownPlace = "CatalogImport.TextInUnknownPlace";

    /// <summary>No rule of ours places these categories, so they stand in the last group of the start page.</summary>
    public const string CategoryWithoutGroup = "CatalogImport.CategoryWithoutGroup";

    /// <summary>The catalog had no category of these zones before.</summary>
    public const string NewZone = "CatalogImport.NewZone";
}
