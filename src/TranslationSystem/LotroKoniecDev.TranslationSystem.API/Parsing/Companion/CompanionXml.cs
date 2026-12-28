using System.Xml;

namespace LotroKoniecDev.TranslationSystem.API.Parsing.Companion;

/// <summary>
/// The one way to open an XML file of LOTRO Companion. The file comes from an upload, so it must not load
/// anything from outside.
/// </summary>
internal static class CompanionXml
{
    private static readonly XmlReaderSettings ReaderSettings = new()
    {
        Async = true,
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreWhitespace = true
    };

    public static XmlReader CreateReader(Stream stream) => XmlReader.Create(stream, ReaderSettings);

    /// <param name="path">Goes in front of the message, for a caller that reads more than one file.</param>
    public static CompanionParseError ToError(XmlException exception, string? path = null)
    {
        // An empty file has no line of its own, and the exception then says 0.
        int lineNumber = Math.Max(1, exception.LineNumber);
        string message = $"The XML is broken: {exception.Message}";

        return new CompanionParseError(lineNumber, null, path is null ? message : $"{path}: {message}");
    }
}
