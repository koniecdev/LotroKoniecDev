using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;

namespace LotroKoniecDev.Frontend.Infrastructure.DesktopReleases;

/// <summary>
/// The website's copy of the desktop app's version grammar (spec 0016, "Version numbers"). The website may
/// not reference the patcher, so <c>DesktopReleaseRuleParityTests</c> keeps this copy in step with the app's
/// <c>DesktopVersion</c>.
/// </summary>
internal sealed partial record DesktopReleaseVersion(int Major, int Minor, int Patch)
{
    public bool IsNewerThan(DesktopReleaseVersion other)
    {
        ArgumentNullException.ThrowIfNull(other);

        return (Major, Minor, Patch).CompareTo((other.Major, other.Minor, other.Patch)) > 0;
    }

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}");

    /// <summary>Three plain numbers with no leading zeros and no suffix, nine digits at most per part.</summary>
    public static bool TryParse(string? value, [NotNullWhen(true)] out DesktopReleaseVersion? version)
    {
        version = null;
        if (value is null)
        {
            return false;
        }

        Match match = VersionPattern().Match(value);
        if (!match.Success)
        {
            return false;
        }

        version = new DesktopReleaseVersion(
            int.Parse(match.Groups[1].ValueSpan, CultureInfo.InvariantCulture),
            int.Parse(match.Groups[2].ValueSpan, CultureInfo.InvariantCulture),
            int.Parse(match.Groups[3].ValueSpan, CultureInfo.InvariantCulture));
        return true;
    }

    [GeneratedRegex(@"\A(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})\z", RegexOptions.CultureInvariant)]
    private static partial Regex VersionPattern();
}
