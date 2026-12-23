namespace LotroKoniecDev.Primitives.Constants;

public static class DatFileConstants
{
    /// <summary>The game file that holds the English texts. A game folder is valid only when it has it.</summary>
    public const string DatFileName = "client_local_English.dat";

    /// <summary>
    /// The game file the desktop app renamed for a clean start, next to where it was (spec 0022). Never the
    /// CLI's <c>.backup</c>, which is the CLI's own file.
    /// </summary>
    public const string SetAsideDatFileName = DatFileName + ".lotropopolsku-odlozony";

    /// <summary>
    /// The end of the name of the journal, the file next to the DAT that <c>datexport.dll</c> and the game's launcher
    /// save through (ADR-0085).
    /// </summary>
    public const string JournalSuffix = ".jrnl";

    public const string LauncherFileName = "LotroLauncher.exe";

    /// <summary>A text file in the DAT archive has 0x25 as the high byte of its file id.</summary>
    public const int TextFileMarker = 0x25;

    /// <summary>
    /// Sits between text pieces in a translation file and marks where the game inserts its own
    /// variables.
    /// </summary>
    public const string PieceSeparator = "<--DO_NOT_TOUCH!-->";

    /// <summary>
    /// The largest value the DAT's variable-length integer can hold. Its two-byte form spends one bit
    /// on the continuation flag and keeps 15 for the number.
    /// </summary>
    public const int MaxVarLenValue = 0x7FFF;

    /// <summary>
    /// The longest text piece the DAT can hold, in UTF-16 code units: its length prefix uses the
    /// <see cref="MaxVarLenValue"/> encoding. A cut-short prefix would throw off every later fragment
    /// in the subfile, so a longer piece can only be refused (ADR-0043).
    /// </summary>
    public const int MaxTextPieceLength = MaxVarLenValue;
}
