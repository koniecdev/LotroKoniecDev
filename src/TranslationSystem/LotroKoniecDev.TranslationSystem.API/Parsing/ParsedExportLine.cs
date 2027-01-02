namespace LotroKoniecDev.TranslationSystem.API.Parsing;

/// <remarks>
/// <see cref="Content"/> is already unescaped (ADR-0039); the args columns keep their file form.
/// <see cref="Approved"/> only mirrors the file: the import does not use it, because approval belongs to
/// the editor. Any value other than <c>0</c> or <c>1</c> is a damaged line. <see cref="SourceDigest"/> was
/// already checked against the row, and is <see langword="null"/> for a six-column upload (ADR-0047).
/// </remarks>
public sealed record ParsedExportRow(
    int FileId,
    long GossipId,
    string Content,
    string ArgsOrder,
    string ArgsId,
    bool Approved,
    string? SourceDigest = null);

public sealed record ExportParseError(int LineNumber, string Message);

/// <summary>
/// Exactly one of <see cref="Row"/> and <see cref="Error"/> is set (spec 0006).
/// </summary>
public readonly record struct ParsedExportLine
{
    public ParsedExportRow? Row { get; }
    public ExportParseError? Error { get; }

    private ParsedExportLine(ParsedExportRow? row, ExportParseError? error)
    {
        Row = row;
        Error = error;
    }

    public static ParsedExportLine ForRow(ParsedExportRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        return new ParsedExportLine(row, null);
    }

    public static ParsedExportLine ForError(ExportParseError error)
    {
        ArgumentNullException.ThrowIfNull(error);

        return new ParsedExportLine(null, error);
    }
}
