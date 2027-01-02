using System.Text;
using System.Text.RegularExpressions;
using LotroKoniecDev.TranslationSystem.Primitives.Constants;

namespace LotroKoniecDev.Frontend.Components.Pages.Editor;

/// <summary>
/// Reads a text with choices, such as <c>#2:{he[m]|she[f]}</c>, the way the player sees it: one version of every
/// choice at a time (#1834).
/// </summary>
internal static partial class ChoiceForms
{
    /// <summary>The longest choice in the game's texts has 14 versions, but a posted one can have any number.</summary>
    private const int MaxForms = 16;

    /// <summary>An order to the game, and the only text of the game with two braces in a row.</summary>
    private const string KeepSpaces = "{{keepspaces}}";

    /// <summary>Both texts with version 1 of every choice, then both with version 2, and so on.</summary>
    public static List<(string English, string Polish)> Pairs(string english, string polish)
    {
        if (!CanRead(english, polish))
        {
            return [(english, polish)];
        }

        int count = Math.Max(CountOf(english), CountOf(polish));
        List<(string English, string Polish)> pairs = new(count);
        for (int form = 0; form < count; form++)
        {
            pairs.Add((Read(english, form), Read(polish, form)));
        }

        return pairs;
    }

    /// <summary>
    /// False when one text has a choice that cannot be read: a typed choice next to one that is read gives false
    /// differences, so both texts stay as typed. So does a Polish text that is too long to save, because every form
    /// is a copy of it and a posted text can be far longer than the textarea allows.
    /// </summary>
    public static bool CanRead(string english, string polish) =>
        polish.Length <= DatFormatConstants.MaxTranslatedTextLength && IsReadable(english) && IsReadable(polish);

    public static Regex.ValueMatchEnumerator ChoicesIn(string text) => Choice().EnumerateMatches(text);

    /// <summary>Every brace belongs to a choice that can be read, or to <see cref="KeepSpaces"/>.</summary>
    private static bool IsReadable(string text)
    {
        int choices = 0;
        foreach (ValueMatch _ in ChoicesIn(text))
        {
            choices++;
        }

        int pairs = choices + 2 * text.AsSpan().Count(KeepSpaces);
        return text.AsSpan().Count('{') == pairs && text.AsSpan().Count('}') == pairs;
    }

    private static int CountOf(string text)
    {
        int count = 1;
        foreach (ValueMatch choice in ChoicesIn(text))
        {
            ReadOnlySpan<char> versions = text.AsSpan(choice.Index, choice.Length);
            count = Math.Max(count, HasOneMarkedVersion(versions) ? 2 : versions.Count('|') + 1);
        }

        return Math.Min(count, MaxForms);
    }

    /// <summary>
    /// A player whom the mark of the only version does not fit sees nothing there, so such a choice has an empty
    /// second version.
    /// </summary>
    private static bool HasOneMarkedVersion(ReadOnlySpan<char> choice) => choice.Contains('[') && !choice.Contains('|');

    /// <summary>
    /// The wiki asks for an empty version in front of a space, as in <c>#1:{[!n]} #1:</c>. Behind a line break such a
    /// version takes the spaces behind it along, so they are no slip at the start of a paragraph.
    /// </summary>
    private static string Read(string text, int form)
    {
        StringBuilder? read = null;
        int copied = 0;
        foreach (ValueMatch choice in ChoicesIn(text))
        {
            read ??= new StringBuilder(text.Length);
            ReadOnlySpan<char> version = VersionOf(text.AsSpan(choice.Index, choice.Length), form);
            read.Append(text, copied, choice.Index - copied);
            read.Append(version);
            copied = choice.Index + choice.Length;
            if (version.IsEmpty && read is [.., '\\', 'n'])
            {
                copied = text.Length - text.AsSpan(copied).TrimStart(' ').Length;
            }
        }

        return read is null ? text : read.Append(text, copied, text.Length - copied).ToString();
    }

    /// <summary>
    /// The version without its mark and what follows it. A blank before the mark stays, because the player sees it.
    /// A choice with fewer versions gives its last one.
    /// </summary>
    private static ReadOnlySpan<char> VersionOf(ReadOnlySpan<char> choice, int form)
    {
        if (form > 0 && HasOneMarkedVersion(choice))
        {
            return [];
        }

        ReadOnlySpan<char> versions = choice[(choice.IndexOf('{') + 1)..^1];
        ReadOnlySpan<char> version = versions;
        int index = 0;
        foreach (Range range in versions.Split('|'))
        {
            version = versions[range];
            if (index == form)
            {
                break;
            }

            index++;
        }

        int mark = version.IndexOf('[');
        return mark < 0 ? version : version[..mark];
    }

    /// <summary>
    /// A bracket may stand only at the end of a version, as its mark, with nothing visible after it. What the game
    /// does with any other is not known, so it is no match. Neither is the inside of <see cref="KeepSpaces"/>. The
    /// label has the limit that the checker's own pattern for a choice has.
    /// </summary>
    [GeneratedRegex(
        @"(?:#-?[0-9]{1,20}:)?(?<!\{)\{[^{}|\[\]]*(?:\[[^ {}|\[\]]+\][\s\p{Cf}]*)?(?:\|[^{}|\[\]]*(?:\[[^ {}|\[\]]+\][\s\p{Cf}]*)?)*\}",
        RegexOptions.CultureInvariant)]
    private static partial Regex Choice();
}
