namespace LotroKoniecDev.Frontend.Tests.Unit.Shared;

public static class TextContentExtensions
{
    /// <summary>
    /// The text as a browser shows it: every run of whitespace is one space, so a test does not depend on
    /// where the markup wraps a line.
    /// </summary>
    public static string WithSingleSpaces(this string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
