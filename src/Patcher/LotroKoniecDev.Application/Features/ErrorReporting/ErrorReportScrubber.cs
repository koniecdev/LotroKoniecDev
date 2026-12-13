using System.Text.RegularExpressions;

namespace LotroKoniecDev.Application.Features.ErrorReporting;

/// <summary>
/// Replaces the player's names in the texts of a report (spec 0020, "Scrubbing"). One expression does it in one
/// pass, so a replacement is never scrubbed again. Where it cannot tell the end of a name, it removes more.
/// </summary>
public sealed class ErrorReportScrubber
{
    public const string ProfilePlaceholder = "%USERPROFILE%";

    public const string UserPlaceholder = "<user>";

    public const string MachinePlaceholder = "<machine>";

    private const string ProfileGroup = "profile";

    private const string UsersFolderGroup = "users";

    private const string MachineGroup = "machine";

    /// <summary>A run of separators: a path inside JSON or C# code has every backslash doubled.</summary>
    private const string Separators = @"[\\/]+";

    /// <summary>An apostrophe can be a part of a name (O'Brien), so it ends one only when no letter follows.</summary>
    private const string EndOfPathPart = @"(?=[\\/""<>|:*?\r\n]|'(?!\p{L})|\z)";

    private const string PathPart = @"(?:[^\\/""'<>|:*?\r\n]|'(?=\p{L}))+";

    private const string NoNameCharacterBefore = @"(?<![\p{L}\p{N}])";

    private const string NoNameCharacterAfter = @"(?![\p{L}\p{N}])";

    private readonly Regex _names;

    public string Scrub(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return _names.Replace(text, Replacement);
    }

    public ErrorReportScrubber(ComputerNames names)
    {
        ArgumentNullException.ThrowIfNull(names);

        _names = new Regex(Pattern(names), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static string Replacement(Match match) => match switch
    {
        _ when match.Groups[ProfileGroup].Success => ProfilePlaceholder,
        _ when match.Groups[UsersFolderGroup] is { Success: true } usersFolder => usersFolder.Value + UserPlaceholder,
        _ when match.Groups[MachineGroup].Success => MachinePlaceholder,
        _ => UserPlaceholder
    };

    private static string Pattern(ComputerNames names)
    {
        string[] profileParts = names.ProfilePath.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        List<string> alternatives = [];
        if (profileParts.Length > 1)
        {
            alternatives.Add($"(?<{ProfileGroup}>{string.Join(Separators, profileParts.Select(Regex.Escape))}){EndOfPathPart}");
        }

        alternatives.Add($"(?<{UsersFolderGroup}>{NoNameCharacterBefore}Users{Separators}){PathPart}");

        IEnumerable<(string Name, string Group)> bareNames =
        [
            (names.AccountName, "user"),
            (profileParts.LastOrDefault() ?? string.Empty, "user"),
            (names.MachineName, MachineGroup),
            (names.HostName, MachineGroup)
        ];

        // The longest first: in "JANEK-PC" the computer's name must win over the account "Janek".
        alternatives.AddRange(bareNames
            .Where(candidate => !string.IsNullOrWhiteSpace(candidate.Name))
            .OrderByDescending(candidate => candidate.Name.Length)
            .Select(candidate =>
                $"{NoNameCharacterBefore}(?<{candidate.Group}>{Regex.Escape(candidate.Name)}){NoNameCharacterAfter}"));

        return string.Join('|', alternatives);
    }
}
