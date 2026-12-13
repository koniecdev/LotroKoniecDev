namespace LotroKoniecDev.Application.Features.ErrorReporting;

/// <summary>What went wrong, as plain data: a crash writes it to a file that the next start reads (spec 0020).</summary>
/// <param name="Step">What the app was doing, in English, as the log names it.</param>
/// <param name="Code">The error's code. With no exception, Sentry groups the reports by step and code.</param>
public sealed record ErrorReportFailure(
    string Step,
    string Code,
    string Message,
    ErrorReportException? Exception = null);
