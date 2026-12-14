using System.Reflection;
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

    private const string UpdateStep = "update the app";

    public static ErrorReportFailure From(string step, Error error) => new(step, error.Code, error.Message);

    public static ErrorReportFailure From(string step, string code, Exception exception)
    {
        Exception cause = WithoutWrapper(exception);
        return new ErrorReportFailure(step, code, cause.Message, ErrorReportException.From(cause));
    }

    public static ErrorReportFailure Update(Error error) => From(UpdateStep, error);

    public static ErrorReportFailure Update(string code, Exception exception) => From(UpdateStep, code, exception);

    /// <summary>
    /// Avalonia calls a click handler through reflection, which wraps every exception from one in the same
    /// sentence. Sentry would show that sentence as the title of every such crash.
    /// </summary>
    private static Exception WithoutWrapper(Exception exception) =>
        exception is TargetInvocationException { InnerException: { } inner } ? WithoutWrapper(inner) : exception;
}
