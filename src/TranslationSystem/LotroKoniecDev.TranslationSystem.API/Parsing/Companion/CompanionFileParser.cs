using System.Xml;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Entities;

namespace LotroKoniecDev.TranslationSystem.API.Parsing.Companion;

/// <summary>
/// Reads one XML file of LOTRO Companion into catalog entries (spec 0008). It only goes forward and keeps no
/// part of the XML, because <c>items.xml</c> alone has 73 MB.
/// </summary>
internal static class CompanionFileParser
{
    /// <summary>
    /// An entry is one row, and so is each text that the file holds. <c>quests.xml</c> has 196,897. All of them stay in
    /// memory until the import ends, and a zip of a few hundred kilobytes can hold millions. A found name does not
    /// count: it adds one row at most to an entry that has at least two.
    /// </summary>
    internal const int MaxRows = 500_000;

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

        List<CompanionRecord> records = [];
        HashSet<int> usedDids = [];
        int rowCount = 0;
        CompanionParseReport report = new();
        CompanionRecordMapper mapper = new(recordMap, categoryList, report);

        try
        {
            using XmlReader reader = CompanionXml.CreateReader(stream);

            while (!report.IsFull && await CompanionXml.ReadAsync(reader))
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
                if (await mapper.MapAsync(recordReader, lineNumber, cancellationToken) is { } record)
                {
                    records.Add(record);

                    // The unique index on the DID and the kind would refuse the second one (ADR-0086).
                    if (!usedDids.Add(record.Did.Value))
                    {
                        report.AddError(new CompanionParseError(
                            lineNumber, record.Did.Value, "An earlier record of this file has the same id."));
                    }

                    rowCount += 1 + record.Texts.Count;
                    if (rowCount > MaxRows)
                    {
                        report.AddError(new CompanionParseError(
                            lineNumber, record.Did.Value, $"The file has more than {MaxRows} entries and texts."));
                        break;
                    }
                }

                // The mapper can stop early on an error. The rest of that record must not count as a new one.
                while (await CompanionXml.ReadAsync(recordReader))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }
        }
        catch (XmlException exception)
        {
            report.AddError(CompanionXml.ToError(exception));
        }

        // An error refuses the whole file, and its records can be incomplete.
        return report.ToResult(report.Errors.Count > 0 ? [] : CreateEntries(records, recordMap));
    }

    private static List<CatalogEntry> CreateEntries(IReadOnlyList<CompanionRecord> records, ICompanionRecordMap recordMap)
    {
        IReadOnlyList<CompanionRecord> named = recordMap.NameGossipId is { } nameGossipId
            ? CompanionFoundNames.AddTo(records, nameGossipId)
            : records;

        return
        [
            .. named.Select(record => CatalogEntry.Create(
                record.Did, recordMap.Kind, record.Name, record.Category, record.Level, record.Texts).Value)
        ];
    }
}
