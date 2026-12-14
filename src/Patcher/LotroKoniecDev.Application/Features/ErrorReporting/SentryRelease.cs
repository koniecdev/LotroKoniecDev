namespace LotroKoniecDev.Application.Features.ErrorReporting;

/// <summary>The release and environment names Sentry groups reports and sessions by (spec 0020, spec 0021).</summary>
public static class SentryRelease
{
    private const string Prefix = "lotro-po-polsku@";

    /// <summary>The version of a build no release workflow stamped.</summary>
    private const string DeveloperVersion = "0.0.0";

    public static string Name(string appVersion) => Prefix + appVersion;

    public static string Environment(string appVersion) => appVersion == DeveloperVersion ? "development" : "production";
}
