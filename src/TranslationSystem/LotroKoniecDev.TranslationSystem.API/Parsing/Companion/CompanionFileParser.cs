using System.Xml;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Entities;

namespace LotroKoniecDev.TranslationSystem.API.Parsing.Companion;

/// <summary>
/// Reads one XML file of LOTRO Companion into catalog entries (spec 0008). It only goes forward and keeps no
/// part of the XML, because <c>quests.xml</c> alone has 35 MB.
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
            // An empty file has no line of its own, and the exception then says 0.
            int lineNumber = Math.Max(1, exception.LineNumber);
            report.AddError(new CompanionParseError(lineNumber, null, $"The XML is broken: {exception.Message}"));
        }

        return report.ToResult(entries);
    }
}
