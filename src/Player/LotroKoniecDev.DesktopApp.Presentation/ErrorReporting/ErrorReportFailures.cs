using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.Domain.Core.BuildingBlocks;

namespace LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;

/// <summary>Makes the one record of a failure that a report starts from (spec 0020, "Steps and codes").</summary>
internal static class ErrorReportFailures
{
    public const string SaveSettingsStep = "save the settings";

    public const string SaveSettingsFailedCode = "Settings.SaveFailed";

    private const string UpdateStep = "update the app";

    public static ErrorReportFailure From(string step, Error error) => new(step, error.Code, error.Message);

    public static ErrorReportFailure From(string step, string code, Exception exception) =>
        new(step, code, exception.Message, ErrorReportException.From(exception));

    public static ErrorReportFailure Update(Error error) => From(UpdateStep, error);

    public static ErrorReportFailure Update(string code, Exception exception) => From(UpdateStep, code, exception);
}
