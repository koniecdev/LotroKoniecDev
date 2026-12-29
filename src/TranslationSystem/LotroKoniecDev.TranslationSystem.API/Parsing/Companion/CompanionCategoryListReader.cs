using System.Xml;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;

namespace LotroKoniecDev.TranslationSystem.API.Parsing.Companion;

/// <summary>
/// Reads one category list of LOTRO Companion (spec 0008). It needs two files: the list turns a code into a
/// text key, and the labels turn that key into the English name.
/// </summary>
internal static class CompanionCategoryListReader
{
    public static string ListPathOf(string listName) => $"enums/{listName}.xml";

    public static string LabelsPathOf(string listName) => $"labels/en/enum-{listName}.xml";

    /// <summary>
    /// Always reads both files, so one answer can name the errors of both. When the list breaks, only the labels
    /// of the codes before the break are checked.
    /// </summary>
    public static async Task<CompanionCategoryListResult> ReadAsync(
        string listName,
        Stream list,
        Stream labels,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(listName);
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(labels);

        CompanionParseReport report = new();

        Dictionary<string, string> keysByCode =
            await ReadKeysAsync(list, ListPathOf(listName), report, cancellationToken);
        Dictionary<string, CatalogEntryCategory> categoriesByKey =
            await ReadCategoriesAsync(labels, LabelsPathOf(listName), [.. keysByCode.Values], report, cancellationToken);

        if (report.Errors.Count > 0)
        {
            return CompanionCategoryListResult.Rejected(report.Errors);
        }

        // From the code to the key and not the other way round, because some codes share a key.
        Dictionary<string, CatalogEntryCategory> categoriesByCode = keysByCode
            .Where(pair => categoriesByKey.ContainsKey(pair.Value))
            .ToDictionary(pair => pair.Key, pair => categoriesByKey[pair.Value]);

        return CompanionCategoryListResult.Read(new CompanionCategoryList(listName, categoriesByCode));
    }

    private static async Task<Dictionary<string, string>> ReadKeysAsync(
        Stream list,
        string path,
        CompanionParseReport report,
        CancellationToken cancellationToken)
    {
        Dictionary<string, string> keysByCode = [];

        await ReadElementsAsync(list, path, "entry", ReadEntry, report, cancellationToken);

        return keysByCode;

        void ReadEntry(XmlReader reader)
        {
            string? code = reader.GetAttribute("code");
            string? key = reader.GetAttribute("name");

            if (!string.IsNullOrWhiteSpace(code) && !string.IsNullOrWhiteSpace(key))
            {
                keysByCode.TryAdd(code.Trim(), key);
            }
        }
    }

    private static async Task<Dictionary<string, CatalogEntryCategory>> ReadCategoriesAsync(
        Stream labels,
        string path,
        HashSet<string> usedKeys,
        CompanionParseReport report,
        CancellationToken cancellationToken)
    {
        Dictionary<string, CatalogEntryCategory> categoriesByKey = [];

        await ReadElementsAsync(labels, path, "label", ReadLabel, report, cancellationToken);

        return categoriesByKey;

        void ReadLabel(XmlReader reader)
        {
            if (reader.GetAttribute("key") is not { } key || !usedKeys.Contains(key) || categoriesByKey.ContainsKey(key))
            {
                return;
            }

            Result<CatalogEntryCategory> categoryResult =
                CatalogEntryCategory.Create(reader.GetAttribute("value") ?? string.Empty);
            if (categoryResult.IsSuccess)
            {
                categoriesByKey.Add(key, categoryResult.Value);
                return;
            }

            if (categoryResult.Error != DomainErrors.CatalogEntry.CategoryProperty.Blank)
            {
                int lineNumber = ((IXmlLineInfo)reader).LineNumber;
                report.AddError(new CompanionParseError(lineNumber, null, $"{path}: {categoryResult.Error.Message}"));
            }
        }
    }

    private static async Task ReadElementsAsync(
        Stream stream,
        string path,
        string elementName,
        Action<XmlReader> readElement,
        CompanionParseReport report,
        CancellationToken cancellationToken)
    {
        try
        {
            using XmlReader reader = CompanionXml.CreateReader(stream);

            while (!report.IsFull && await CompanionXml.ReadAsync(reader))
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (reader.NodeType is XmlNodeType.Element && reader.LocalName == elementName)
                {
                    readElement(reader);
                }
            }
        }
        catch (XmlException exception)
        {
            report.AddError(CompanionXml.ToError(exception, path));
        }
    }
}
