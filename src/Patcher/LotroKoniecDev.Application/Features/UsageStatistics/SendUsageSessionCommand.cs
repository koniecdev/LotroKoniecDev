using LotroKoniecDev.Application.Abstractions.Messaging;

namespace LotroKoniecDev.Application.Features.UsageStatistics;

/// <summary>Sends one session update to Sentry. Only the consent to usage statistics may start it (spec 0021).</summary>
public sealed record SendUsageSessionCommand(UsageSessionUpdate Update) : ICommand<Result>;
