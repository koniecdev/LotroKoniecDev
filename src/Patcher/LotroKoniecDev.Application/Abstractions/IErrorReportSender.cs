using LotroKoniecDev.Application.Features.ErrorReporting;

namespace LotroKoniecDev.Application.Abstractions;

public interface IErrorReportSender
{
    /// <summary>A success means the receiver took the report, not that it kept it (ADR-0081).</summary>
    Task<Result> SendAsync(ErrorReportPayload payload, CancellationToken cancellationToken);
}
