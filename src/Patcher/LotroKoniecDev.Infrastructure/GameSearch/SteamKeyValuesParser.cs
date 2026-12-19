using System.Text;

namespace LotroKoniecDev.Infrastructure.GameSearch;

/// <summary>
/// Reads Valve's KeyValues text, the format of Steam's library list and app manifests. Other accounts on
/// the PC may write those files (ADR-0069), so it reads without recursion and refuses deep nesting
/// (ADR-0067 §7). Steam puts every key and value in quotes, so a bare word is refused.
/// </summary>
internal static class SteamKeyValuesParser
{
    /// <summary>Steam's files nest three levels; the rest is room for a new Steam version.</summary>
    internal const int MaxDepth = 8;

    private const char ByteOrderMark = '\uFEFF';

    private static readonly SteamKeyValues Broken = new(SteamFileStatus.Broken, []);

    internal static SteamKeyValues Parse(string text)
    {
        List<SteamKeyValue> pairs = [];
        List<string> openKeys = [];
        string? key = null;
        int position = text.Length > 0 && text[0] == ByteOrderMark ? 1 : 0;

        while (position < text.Length)
        {
            char current = text[position];
            if (char.IsWhiteSpace(current))
            {
                position++;
                continue;
            }

            if (current == '/' && position + 1 < text.Length && text[position + 1] == '/')
            {
                int lineEnd = text.IndexOf('\n', position);
                position = lineEnd < 0 ? text.Length : lineEnd + 1;
                continue;
            }

            switch (current)
            {
                case '"':
                    string? token = ReadQuoted(text, ref position);
                    if (token is null)
                    {
                        return Broken;
                    }

                    if (key is null)
                    {
                        key = token;
                    }
                    else
                    {
                        pairs.Add(new SteamKeyValue([.. openKeys, key], token));
                        key = null;
                    }

                    break;
                case '{':
                    if (key is null)
                    {
                        return Broken;
                    }

                    if (openKeys.Count == MaxDepth)
                    {
                        return new SteamKeyValues(SteamFileStatus.TooDeep, []);
                    }

                    openKeys.Add(key);
                    key = null;
                    position++;
                    break;
                case '}':
                    if (key is not null || openKeys.Count == 0)
                    {
                        return Broken;
                    }

                    openKeys.RemoveAt(openKeys.Count - 1);
                    position++;
                    break;
                default:
                    return Broken;
            }
        }

        return key is null && openKeys.Count == 0
            ? new SteamKeyValues(SteamFileStatus.Read, pairs)
            : Broken;
    }

    /// <summary>Starts on the opening quote; returns null when the text ends before the closing one.</summary>
    private static string? ReadQuoted(string text, ref int position)
    {
        StringBuilder value = new();
        int index = position + 1;
        while (index < text.Length)
        {
            char current = text[index];
            if (current == '"')
            {
                position = index + 1;
                return value.ToString();
            }

            if (current == '\\' && index + 1 < text.Length && Unescape(text[index + 1]) is char unescaped)
            {
                value.Append(unescaped);
                index += 2;
                continue;
            }

            value.Append(current);
            index++;
        }

        return null;
    }

    /// <summary>Another backslash stays as it is, so a path written without escapes still reads whole.</summary>
    private static char? Unescape(char escaped) => escaped switch
    {
        '\\' => '\\',
        '"' => '"',
        'n' => '\n',
        't' => '\t',
        _ => null
    };
}
