using System.Xml;
using System.Xml.Linq;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Entities;

namespace LotroKoniecDev.TranslationSystem.API.Parsing.Companion;

/// <summary>
/// Reads one XML file of LOTRO Companion into catalog entries (spec 0008). It loads one record of the file
/// at a time, because <c>quests.xml</c> alone has 35 MB.
/// </summary>
internal static class CompanionFileParser
{
    private static readonly XmlReaderSettings ReaderSettings = new()
    {
        Async = true,
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreWhitespace = true
    };

    public static async Task<CompanionParseResult> ParseAsync(
        Stream stream,
        ICompanionRecordMap recordMap,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(recordMap);

        List<CatalogEntry> entries = [];
        CompanionParseReport report = new();
        CompanionRecordMapper mapper = new(recordMap, report);

        try
        {
            using XmlReader reader = XmlReader.Create(stream, ReaderSettings);

            while (!report.IsFull && await reader.ReadAsync())
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (reader.NodeType is not XmlNodeType.Element || reader.LocalName != recordMap.RecordName)
                {
                    continue;
                }

                int lineNumber = ((IXmlLineInfo)reader).LineNumber;

                // Not XNode.ReadFromAsync: it also reads the node after the record, so broken XML there would
                // hide the errors of this record.
                using XmlReader recordReader = reader.ReadSubtree();
                XElement record = await XElement.LoadAsync(recordReader, LoadOptions.None, cancellationToken);

                if (mapper.Map(record, lineNumber) is { } entry)
                {
                    entries.Add(entry);
                }
            }
        }
        catch (XmlException exception)
        {
            // An empty file has no line of its own, and the exception then says 0.
            int lineNumber = Math.Max(1, exception.LineNumber);
            report.AddError(new CompanionParseError(lineNumber, null, $"The XML is broken: {exception.Message}"));
        }

        return report.ToResult(entries);
    }
}
