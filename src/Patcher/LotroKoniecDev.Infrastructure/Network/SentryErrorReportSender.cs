using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.Domain.Core.Monads;

namespace LotroKoniecDev.Infrastructure.Network;

/// <summary>Posts one report to Sentry in its documented envelope format, without the Sentry SDK (ADR-0081 §3).</summary>
public sealed class SentryErrorReportSender : IErrorReportSender
{
    public const string AttachmentFileName = "LotroPoPolsku.log";

    private readonly HttpClient _httpClient;
    private readonly Uri _dsn;
    private readonly TimeProvider _timeProvider;

    public Task<Result> SendAsync(ErrorReportPayload payload, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);

        SentryEnvelope envelope = new(_httpClient, _dsn);
        envelope.WriteHeader(new EnvelopeHeader(payload.ReportNumber, _timeProvider.GetUtcNow()));
        envelope.WriteItem(length => new EventItemHeader("event", length, "application/json"), payload.EventJson);
        if (payload.LogText.Length > 0)
        {
            envelope.WriteItem(
                length => new AttachmentItemHeader("attachment", length, "text/plain", AttachmentFileName), payload.LogText);
        }

        return envelope.PostAsync(isServerErrorTemporary: false, cancellationToken);
    }

    /// <param name="httpClient">It must not follow redirects: the report goes to this one address only.</param>
    /// <param name="dsn">The address of the Sentry project, <c>https://{public key}@{host}/{project id}</c>.</param>
    public SentryErrorReportSender(HttpClient httpClient, Uri dsn, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(dsn);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _httpClient = httpClient;
        _dsn = dsn;
        _timeProvider = timeProvider;
    }

    private sealed record EnvelopeHeader(string EventId, DateTimeOffset SentAt);

    private sealed record EventItemHeader(string Type, int Length, string ContentType);

    private sealed record AttachmentItemHeader(string Type, int Length, string ContentType, string Filename);
}
