using System.Reflection;
using LotroKoniecDev.Application.Features.AppUpdating;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.Domain.Core.BuildingBlocks;

namespace LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;

/// <summary>Makes the one record of a failure that a report starts from (spec 0020, "Steps and codes").</summary>
internal static class ErrorReportFailures
{
    public const string SaveSettingsStep = "save the settings";

    public const string SaveSettingsFailedCode = "Settings.SaveFailed";

    public const string SaveConsentStep = "save the consent";

    public const string SaveConsentFailedCode = "Consent.SaveFailed";

    /// <summary>The start the installer made after it failed: the update record names the version it could not install (#1723).</summary>
    public const string InstallerFailedBeforeCode = "AppUpdate.InstallerFailedBefore";

    private const string UpdateStep = "update the app";

    public static ErrorReportFailure From(string step, Error error) => new(step, error.Code, error.Message);

    public static ErrorReportFailure From(string step, string code, Exception exception)
    {
        Exception cause = WithoutWrapper(exception);
        return new ErrorReportFailure(step, code, cause.Message, ErrorReportException.From(cause));
    }

    public static ErrorReportFailure Update(Error error) => From(UpdateStep, error);

    public static ErrorReportFailure Update(string code, Exception exception) => From(UpdateStep, code, exception);

    public static ErrorReportFailure InstallerFailed(Error error, DesktopVersion version) =>
        new(UpdateStep, error.Code, $"{error.Message} Version {version} was not installed.");

    /// <param name="version"><c>null</c> when the update record could not be read.</param>
    public static ErrorReportFailure InstallerFailedBefore(string? version) =>
        new(UpdateStep, InstallerFailedBeforeCode, $"The installer could not install version {version ?? "unknown"} and started the app again.");

    /// <summary>
    /// Avalonia calls a click handler through reflection, which wraps every exception from one in the same
    /// sentence. Sentry would show that sentence as the title of every such crash.
    /// </summary>
    private static Exception WithoutWrapper(Exception exception) =>
        exception is TargetInvocationException { InnerException: { } inner } ? WithoutWrapper(inner) : exception;
}
