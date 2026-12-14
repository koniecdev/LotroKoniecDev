using LotroKoniecDev.Application.Abstractions.Messaging;

namespace LotroKoniecDev.Application.Features.ErrorReporting;

/// <summary>
/// Sends one report to Sentry. Only the player's click may start it, or the player's consent to automatic crash
/// reports (ADR-0081 §2 as amended, spec 0021).
/// </summary>
public sealed record SendErrorReportCommand(ErrorReportPayload Payload) : ICommand<Result>;
