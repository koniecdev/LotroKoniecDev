using LotroKoniecDev.Application.Abstractions.Messaging;

namespace LotroKoniecDev.Application.Features.ErrorReporting;

/// <summary>Sends one report to Sentry. Only the player's click may start it (ADR-0081 §2).</summary>
public sealed record SendErrorReportCommand(ErrorReportPayload Payload) : ICommand<Result>;
