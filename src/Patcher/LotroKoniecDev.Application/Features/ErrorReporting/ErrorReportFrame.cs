namespace LotroKoniecDev.Application.Features.ErrorReporting;

/// <param name="Module">The type that holds the method, with its namespace.</param>
/// <param name="FileName">The source file with no folder. <c>null</c> in a release, which ships no symbols.</param>
public sealed record ErrorReportFrame(string Module, string Function, string? FileName, int? Line);
