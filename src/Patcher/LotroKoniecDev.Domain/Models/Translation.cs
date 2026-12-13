using LotroKoniecDev.Primitives.Constants;

namespace LotroKoniecDev.Domain.Models;

/// <summary>
/// One row of the translation file: the Polish for a single text fragment.
/// </summary>
public sealed class Translation
{
    private const char LineSeparator = '\u2028';
    private const char ParagraphSeparator = '\u2029';

    public int FileId { get; init; }
    public ulong GossipId { get; init; }

    /// <summary>
    /// The raw fragment text, ready to go into the DAT. The parser has already turned the file's
    /// escape sequences back into real characters (ADR-0039), so this never holds a two-character
    /// <c>\n</c>.
    /// </summary>
    public string Content { get; init; } = string.Empty;
    public int[]? ArgsOrder { get; init; }
    public int[]? ArgsId { get; init; }
    public bool IsApproved { get; init; } = true;

    /// <summary>
    /// The <c>source_digest</c> column (ADR-0047): 16 hex characters naming the English this
    /// translation was written against, or <see langword="null"/> on a six-column line. The parser
    /// accepts a row without it, so a six-column file still parses and the game still starts; the
    /// patcher's write guard refuses the row.
    /// </summary>
    public string? SourceDigest { get; init; }

    public bool HasArguments => ArgsOrder is { Length: > 0 };

    /// <summary>The same value as <see cref="GossipId"/>, under the name the DAT uses.</summary>
    public ulong FragmentId => GossipId;

    public string[] GetPieces() =>
        Content.Split([DatFileConstants.PieceSeparator], StringSplitOptions.None);

    /// <summary>
    /// The first character of <see cref="Content"/> that no text of the game uses, or null: a control
    /// character other than a tab, CR or LF, or one of the two Unicode separators. Nobody knows how the
    /// game shows one, so such a row is not written (ADR-0043). The TMS keeps its own copy of the rule, and
    /// <c>ParserContractParityTests</c> keeps the two equal.
    /// </summary>
    public char? FindUnsupportedCharacter()
    {
        foreach (char character in Content)
        {
            if (IsUnsupported(character))
            {
                return character;
            }
        }

        return null;
    }

    public override string ToString() =>
        $"Translation[File={FileId}, Gossip={GossipId}, Length={Content.Length}]";

    private static bool IsUnsupported(char character) =>
        character is LineSeparator or ParagraphSeparator
        || char.IsControl(character) && character is not ('\t' or '\r' or '\n');
}
