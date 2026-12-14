namespace LotroKoniecDev.Application.Features.UsageStatistics;

/// <summary>The session of the run that wrote the file.</summary>
/// <param name="EndedAt">When the run ended normally, or <c>null</c> while it runs, or when it never ended cleanly.</param>
/// <param name="IsInitSent">Whether Sentry answered the session's first update, so no later update counts it again.</param>
public sealed record UsageSessionState(Guid SessionId, DateTimeOffset StartedAt, DateTimeOffset? EndedAt, bool IsInitSent);
