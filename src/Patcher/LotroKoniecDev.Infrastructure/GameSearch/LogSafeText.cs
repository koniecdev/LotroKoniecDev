namespace LotroKoniecDev.Infrastructure.GameSearch;

/// <summary>
/// The game search logs paths and names that other accounts or programs on the PC wrote (#1682). A character that
/// some reader of the log takes as a line break would forge a line: every control character, and U+2028 and
/// U+2029, which Unicode calls line and paragraph breaks. The app's report window breaks a line at each of them.
/// </summary>
public static class LogSafeText
{
    /// <summary>Longer than any real path a player has, short enough that one value cannot flood the log.</summary>
    public const int MaxPrintedLength = 500;

    public static bool CanBreakALine(char character) =>
        char.IsControl(character) || character is '\u2028' or '\u2029';

    public static string Printable(string value)
    {
        string safe = string.Concat(value.Select(character => CanBreakALine(character) ? '?' : character));
        if (safe.Length <= MaxPrintedLength)
        {
            return safe;
        }

        // A cut between the two halves of one character would leave half of it in the log.
        int kept = char.IsHighSurrogate(safe[MaxPrintedLength - 1]) ? MaxPrintedLength - 1 : MaxPrintedLength;
        return $"{safe[..kept]}… (characters cut: {safe.Length - kept})";
    }
}
