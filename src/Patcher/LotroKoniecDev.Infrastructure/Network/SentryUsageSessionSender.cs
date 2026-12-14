using System.Globalization;
using System.Text;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.Application.Features.UsageStatistics;
using LotroKoniecDev.Domain.Core.Monads;

namespace LotroKoniecDev.Infrastructure.Network;

/// <summary>
/// Posts one session update to Sentry for its Release Health (spec 0021), in the same envelope format as a report.
/// The envelope's header holds no event id, because a session is not an event.
/// </summary>
public sealed class SentryUsageSessionSender : IUsageSessionSender
{
    private readonly HttpClient _httpClient;
    private readonly Uri _dsn;
    private readonly TimeProvider _timeProvider;

    public Task<Result> SendAsync(UsageSessionUpdate update, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);

        SentryEnvelope envelope = new(_httpClient, _dsn);

        // Sentry uses this time to correct a wrong clock on the player's computer, within its own limits (spec 0021).
        envelope.WriteHeader(new EnvelopeHeader(_timeProvider.GetUtcNow()));
        envelope.WriteItem(length => new SessionItemHeader("session", length), ToJson(update));
        return envelope.PostAsync(isServerErrorTemporary: true, cancellationToken);
    }

    /// <param name="httpClient">It must not follow redirects: the update goes to this one address only.</param>
    /// <param name="dsn">The address of the Sentry project, <c>https://{public key}@{host}/{project id}</c>.</param>
    public SentryUsageSessionSender(HttpClient httpClient, Uri dsn, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(dsn);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _httpClient = httpClient;
        _dsn = dsn;
        _timeProvider = timeProvider;
    }

    private static string ToJson(UsageSessionUpdate update) =>
        Encoding.UTF8.GetString(SentryEnvelope.ToJson(new SessionDto(
            update.SessionId.ToString("D"),
            update.InstallationId.ToString("D"),
            update.Init,
            ToTime(update.StartedAt),
            ToTime(update.Timestamp),
            update.Status.ToString().ToLowerInvariant(),
            update.Errors,
            new AttributesDto(SentryRelease.Name(update.AppVersion), SentryRelease.Environment(update.AppVersion)))));

    private static string ToTime(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private sealed record EnvelopeHeader(DateTimeOffset SentAt);

    private sealed record SessionItemHeader(string Type, int Length);

    private sealed record SessionDto(
        string Sid,
        string Did,
        bool Init,
        string Started,
        string Timestamp,
        string Status,
        int Errors,
        AttributesDto Attrs);

    private sealed record AttributesDto(string Release, string Environment);
}
