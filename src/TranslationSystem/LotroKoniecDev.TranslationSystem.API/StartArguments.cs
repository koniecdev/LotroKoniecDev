namespace LotroKoniecDev.TranslationSystem.API;

/// <summary>
/// Reads what the program was started for (#1822). .NET ignores an argument it cannot read as a setting, so a
/// mistyped word would start a second web server, with its background workers, on a box that must have only
/// one (ADR-0021 §5). A first argument of that kind is refused instead.
/// </summary>
internal static class StartArguments
{
    /// <summary>Alone, it runs <c>NothingToTranslateMarker</c> instead of the web server.</summary>
    public const string MarkNothingToTranslateWord = "mark-nothing-to-translate";

    public static StartMode Read(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (args is [MarkNothingToTranslateWord])
        {
            return StartMode.MarkNothingToTranslate;
        }

        // .NET would take "--mark-nothing-to-translate x" for a setting.
        if (args.Any(IsAFormOfTheWord))
        {
            return StartMode.Refused;
        }

        return args.Count == 0 || IsASetting(args[0], hasNext: args.Count > 1)
            ? StartMode.WebServer
            : StartMode.Refused;
    }

    private static bool IsAFormOfTheWord(string argument) =>
        string.Equals(
            argument.Split('=')[0].TrimStart('-', '/'),
            MarkNothingToTranslateWord,
            StringComparison.OrdinalIgnoreCase);

    /// <summary>The forms .NET reads: <c>key=value</c> with or without a prefix, and <c>--key value</c>.</summary>
    private static bool IsASetting(string argument, bool hasNext) =>
        argument.Contains('=', StringComparison.Ordinal)
        || hasNext && (argument.StartsWith("--", StringComparison.Ordinal) || argument.StartsWith('/'));
}
