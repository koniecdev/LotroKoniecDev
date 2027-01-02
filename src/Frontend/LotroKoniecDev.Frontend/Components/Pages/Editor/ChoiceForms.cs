using System.Text;
using System.Text.RegularExpressions;

namespace LotroKoniecDev.Frontend.Components.Pages.Editor;

/// <summary>
/// Reads a text with choices, such as <c>#2:{he[m]|she[f]}</c>, the way the player sees it: one version of every
/// choice at a time (#1834). A choice inside another one leaves the outer one as typed.
/// </summary>
internal static partial class ChoiceForms
{
    /// <summary>The longest choice in the game's texts has 14 versions, but a posted one can have any number.</summary>
    private const int MaxForms = 16;

    /// <summary>
    /// Both texts with version 1 of every choice, then both with version 2, and so on. They come one pair at a time,
    /// because a posted text can be far longer than the textarea allows.
    /// </summary>
    public static IEnumerable<(string English, string Polish)> Pairs(string english, string polish)
    {
        int count = Math.Max(CountOf(english), CountOf(polish));
        for (int form = 0; form < count; form++)
        {
            yield return (Read(english, form), Read(polish, form));
        }
    }

    public static Regex.ValueMatchEnumerator ChoicesIn(string text) => Choice().EnumerateMatches(text);

    private static int CountOf(string text)
    {
        int count = 1;
        foreach (ValueMatch choice in ChoicesIn(text))
        {
            count = Math.Max(count, text.AsSpan(choice.Index, choice.Length).Count('|') + 1);
        }

        return Math.Min(count, MaxForms);
    }

    private static string Read(string text, int form)
    {
        StringBuilder? read = null;
        int copied = 0;
        foreach (ValueMatch choice in ChoicesIn(text))
        {
            read ??= new StringBuilder(text.Length);
            read.Append(text, copied, choice.Index - copied);
            read.Append(VersionOf(text.AsSpan(choice.Index, choice.Length), form));
            copied = choice.Index + choice.Length;
        }

        return read is null ? text : read.Append(text, copied, text.Length - copied).ToString();
    }

    /// <summary>
    /// The version without its mark and the blanks after it. A blank before the mark stays, because the player sees
    /// it. A choice with fewer versions gives its last one.
    /// </summary>
    private static ReadOnlySpan<char> VersionOf(ReadOnlySpan<char> choice, int form)
    {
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
    /// A bracket may stand only at the end of a version, as its mark. What the game does with any other is not known,
    /// so such a choice stays as typed. <c>{{keepspaces}}</c> is an order to the game and no choice. The label has a
    /// limit, because without one the match allocates for every <c>#</c> of the text.
    /// </summary>
    [GeneratedRegex(
        @"(?:#-?[0-9]{1,20}:)?(?<!\{)\{[^{}|\[\]]*(?:\[[^ {}|\[\]]+\][ \t\u00A0]*)?(?:\|[^{}|\[\]]*(?:\[[^ {}|\[\]]+\][ \t\u00A0]*)?)*\}",
        RegexOptions.CultureInvariant)]
    private static partial Regex Choice();
}
