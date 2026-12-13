using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;

namespace LotroKoniecDev.Infrastructure.Network;

/// <summary>
/// Posts one report to Sentry in its documented envelope format, without the Sentry SDK (ADR-0081 §3). Only
/// the status of the answer is read: the rest is input from outside that nothing here needs (ADR-0067 §7).
/// </summary>
public sealed class SentryErrorReportSender : IErrorReportSender
{
    public const string AttachmentFileName = "LotroPoPolsku.log";

    private const string ClientName = "lotro-po-polsku/1.0";

    private const string EnvelopeMediaType = "application/x-sentry-envelope";

    private static readonly JsonSerializerOptions HeaderJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    private readonly HttpClient _httpClient;
    private readonly Uri _envelopeUri;
    private readonly string _publicKey;
    private readonly TimeProvider _timeProvider;

    public async Task<Result> SendAsync(ErrorReportPayload payload, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);

        try
        {
            using HttpRequestMessage request = new(HttpMethod.Post, _envelopeUri) { Content = ToEnvelope(payload) };
            request.Headers.Add("X-Sentry-Auth", $"Sentry sentry_version=7, sentry_client={ClientName}, sentry_key={_publicKey}");

            using HttpResponseMessage response = await _httpClient.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

            return response.StatusCode switch
            {
                HttpStatusCode.TooManyRequests => Result.Failure(DomainErrors.ErrorReport.LimitReached),
                _ when response.IsSuccessStatusCode => Result.Success(),
                _ => Result.Failure(DomainErrors.ErrorReport.Refused((int)response.StatusCode))
            };
        }
        catch (HttpRequestException ex)
        {
            return Result.Failure(DomainErrors.ErrorReport.NetworkError(ex.Message));
        }
        catch (OperationCanceledException ex)
        {
            return Result.Failure(DomainErrors.ErrorReport.NetworkError(ex.Message));
        }
    }

    /// <param name="httpClient">It must not follow redirects: the report goes to this one address only.</param>
    /// <param name="dsn">The address of the Sentry project, <c>https://{public key}@{host}/{project id}</c>.</param>
    public SentryErrorReportSender(HttpClient httpClient, Uri dsn, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(dsn);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _httpClient = httpClient;
        _envelopeUri = new Uri($"{dsn.GetLeftPart(UriPartial.Scheme)}{dsn.Authority}/api{dsn.AbsolutePath}/envelope/");
        _publicKey = dsn.UserInfo;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// One JSON line for the envelope, then a JSON line and the bytes of each item. The length in an item's
    /// line lets its bytes hold line breaks, so the report goes out exactly as the player saw it.
    /// </summary>
    private ByteArrayContent ToEnvelope(ErrorReportPayload payload)
    {
        using MemoryStream envelope = new();
        WriteLine(envelope, ToJson(new EnvelopeHeader(payload.ReportNumber, _timeProvider.GetUtcNow())));
        WriteItem(envelope, "event", "application/json", fileName: null, payload.EventJson);
        if (payload.LogText.Length > 0)
        {
            WriteItem(envelope, "attachment", "text/plain", AttachmentFileName, payload.LogText);
        }

        ByteArrayContent content = new(envelope.ToArray());
        content.Headers.ContentType = new MediaTypeHeaderValue(EnvelopeMediaType);
        return content;
    }

    private static void WriteItem(MemoryStream envelope, string type, string contentType, string? fileName, string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        WriteLine(envelope, fileName is null
            ? ToJson(new EventItemHeader(type, bytes.Length, contentType))
            : ToJson(new AttachmentItemHeader(type, bytes.Length, contentType, fileName)));
        WriteLine(envelope, bytes);
    }

    private static void WriteLine(MemoryStream envelope, byte[] bytes)
    {
        envelope.Write(bytes);
        envelope.WriteByte((byte)'\n');
    }

    private static byte[] ToJson<T>(T header) => JsonSerializer.SerializeToUtf8Bytes(header, HeaderJsonOptions);

    private sealed record EnvelopeHeader(string EventId, DateTimeOffset SentAt);

    private sealed record EventItemHeader(string Type, int Length, string ContentType);

    private sealed record AttachmentItemHeader(string Type, int Length, string ContentType, string Filename);
}
