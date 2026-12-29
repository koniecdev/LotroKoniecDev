using System.Xml;

namespace LotroKoniecDev.TranslationSystem.API.Parsing.Companion;

/// <summary>
/// The one way to open an XML file of LOTRO Companion. The file comes from an upload, so it must not load
/// anything from outside.
/// </summary>
internal static class CompanionXml
{
    /// <summary>
    /// The deepest place in the real files is on level 7. The reader keeps every open element in memory and has
    /// no limit of its own, so a broken file with a million nested elements must stop early.
    /// </summary>
    internal const int MaxDepth = 128;

    private static readonly XmlReaderSettings ReaderSettings = new()
    {
        Async = true,
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreWhitespace = true
    };

    public static XmlReader CreateReader(Stream stream) => XmlReader.Create(stream, ReaderSettings);

    /// <summary>
    /// Reads the next node and refuses one below <see cref="MaxDepth"/>. A reader of one record counts from
    /// that record.
    /// </summary>
    public static async Task<bool> ReadAsync(XmlReader reader)
    {
        bool hasNode = await reader.ReadAsync();

        if (reader.Depth > MaxDepth)
        {
            IXmlLineInfo lineInfo = (IXmlLineInfo)reader;
            throw new XmlException(
                $"An element is nested deeper than {MaxDepth} levels.", null, lineInfo.LineNumber, lineInfo.LinePosition);
        }

        return hasNode;
    }

    /// <param name="path">Goes in front of the message, for a caller that reads more than one file.</param>
    public static CompanionParseError ToError(XmlException exception, string? path = null)
    {
        // An empty file has no line of its own, and the exception then says 0.
        int lineNumber = Math.Max(1, exception.LineNumber);
        string message = $"The XML is broken: {exception.Message}";

        return new CompanionParseError(lineNumber, null, path is null ? message : $"{path}: {message}");
    }
}
