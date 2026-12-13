namespace LotroKoniecDev.Application.Features.ErrorReporting;

/// <param name="Module">The type that holds the method, with its namespace.</param>
/// <param name="FileName">The source file with no folder, or <c>null</c> for code without symbols, such as .NET's own.</param>
public sealed record ErrorReportFrame(string Module, string Function, string? FileName, int? Line);
