namespace LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;

/// <summary>
/// The codes of <see cref="CatalogImportWarning.Code"/>. The website has the Polish text of each one, in
/// <c>CatalogImportWarningDisplay</c>.
/// </summary>
public static class CatalogImportWarningCodes
{
    /// <summary>The zip lacks one or both files of a category list, so the categories keep their numbers.</summary>
    public const string CategoryListMissing = "CatalogImport.CategoryListMissing";

    /// <summary>Records with no texts were left out.</summary>
    public const string RecordWithoutTexts = "CatalogImport.RecordWithoutTexts";

    /// <summary>Records with no name were left out.</summary>
    public const string RecordWithoutName = "CatalogImport.RecordWithoutName";

    /// <summary>The category list has no English name for a category, so the category kept its number.</summary>
    public const string CategoryWithoutName = "CatalogImport.CategoryWithoutName";

    /// <summary>Texts at a place the parser does not know were not read.</summary>
    public const string TextInUnknownPlace = "CatalogImport.TextInUnknownPlace";
}
