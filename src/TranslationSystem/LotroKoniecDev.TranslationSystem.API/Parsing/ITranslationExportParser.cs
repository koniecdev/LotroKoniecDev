namespace LotroKoniecDev.TranslationSystem.API.Parsing;

internal interface ITranslationExportParser
{
    /// <summary>
    /// Rows and errors in the order the file is read (spec 0006). Two errors end the stream: an invalid UTF-8 sequence, and
    /// a row without a <c>source_digest</c> in a file where another row has one (ADR-0047). The second one
    /// can name a row that was already returned, so no row may be stored before one whole read without an
    /// error.
    /// </summary>
    IAsyncEnumerable<ParsedExportLine> ParseLinesAsync(Stream stream, CancellationToken cancellationToken);
}
