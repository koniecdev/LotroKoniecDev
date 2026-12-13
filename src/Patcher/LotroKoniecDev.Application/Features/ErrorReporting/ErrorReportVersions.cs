using System.Globalization;

namespace LotroKoniecDev.Application.Features.ErrorReporting;

/// <param name="App">The version the app was built with, <c>X.Y.Z</c>.</param>
/// <param name="OperatingSystem">The version of Windows.</param>
/// <param name="Runtime">The version of .NET.</param>
public sealed record ErrorReportVersions(string App, string OperatingSystem, string Runtime)
{
    public static ErrorReportVersions Current(string appVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appVersion);

        return new ErrorReportVersions(
            appVersion,
            Environment.OSVersion.Version.ToString(),
            string.Create(CultureInfo.InvariantCulture, $"{Environment.Version}"));
    }
}
