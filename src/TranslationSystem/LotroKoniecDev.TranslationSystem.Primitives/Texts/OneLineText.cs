using System.Text;

namespace LotroKoniecDev.TranslationSystem.Primitives.Texts;

public static class OneLineText
{
    /// <summary>
    /// Some names in the game hold a line break. A page shows it as a space, so a search for the name as
    /// the page shows it must find a space too.
    /// </summary>
    public static string From(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        // No Split: it makes a string of every word, and the callers check the length only after this.
        StringBuilder line = new();
        foreach (char character in text)
        {
            if (!char.IsWhiteSpace(character))
            {
                line.Append(character);
            }
            else if (line.Length > 0 && line[^1] is not ' ')
            {
                line.Append(' ');
            }
        }

        return line.ToString().TrimEnd(' ');
    }
}
