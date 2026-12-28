using System.Xml;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Entities;

namespace LotroKoniecDev.TranslationSystem.API.Parsing.Companion;

/// <summary>
/// Reads one XML file of LOTRO Companion into catalog entries (spec 0008). It only goes forward and keeps no
/// part of the XML, because <c>quests.xml</c> alone has 35 MB.
/// </summary>
internal static class CompanionFileParser
{
    /// <param name="categoryLists">
    /// Every category list of the upload, each name only once. The parser takes only the one that the kind names.
    /// Without it, a category keeps its number.
    /// </param>
    public static async Task<CompanionParseResult> ParseAsync(
        Stream stream,
        ICompanionRecordMap recordMap,
        IReadOnlyCollection<CompanionCategoryList> categoryLists,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(recordMap);
        ArgumentNullException.ThrowIfNull(categoryLists);

        CompanionCategoryList? categoryList =
            categoryLists.SingleOrDefault(list => list.Name == recordMap.CategoryListName);

        List<CatalogEntry> entries = [];
        CompanionParseReport report = new();
        CompanionRecordMapper mapper = new(recordMap, categoryList, report);

        try
        {
            using XmlReader reader = CompanionXml.CreateReader(stream);

            while (!report.IsFull && await reader.ReadAsync())
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (reader.NodeType is not XmlNodeType.Element || reader.LocalName != recordMap.RecordName)
                {
                    continue;
                }

                int lineNumber = ((IXmlLineInfo)reader).LineNumber;

                // Not disposed on purpose. It owns nothing, and Dispose would read the rest of the record, also
                // after a cancellation.
                XmlReader recordReader = reader.ReadSubtree();
                if (await mapper.MapAsync(recordReader, lineNumber, cancellationToken) is { } entry)
                {
                    entries.Add(entry);
                }

                // The mapper can stop early on an error. The rest of that record must not count as a new one.
                while (await recordReader.ReadAsync())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }
        }
        catch (XmlException exception)
        {
            report.AddError(CompanionXml.ToError(exception));
        }

        return report.ToResult(entries);
    }
}
