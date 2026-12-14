using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;

namespace LotroKoniecDev.Infrastructure.Network;

/// <summary>
/// Sentry's documented envelope, shared by the report sender and the session sender (ADR-0081 §3). Only the status
/// of the answer is read: the rest is input from outside that nothing here needs (ADR-0067 §7).
/// </summary>
internal sealed class SentryEnvelope
{
    private const string ClientName = "lotro-po-polsku/1.0";

    private const string EnvelopeMediaType = "application/x-sentry-envelope";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    private readonly HttpClient _httpClient;
    private readonly Uri _envelopeUri;
    private readonly string _publicKey;
    private readonly ArrayBufferWriter<byte> _body = new();

    /// <summary>The envelope's own line. It must come first.</summary>
    public void WriteHeader<T>(T header) => WriteLine(ToJson(header));

    /// <summary>
    /// A JSON line, then the bytes. The length in that line lets the bytes hold line breaks, so a text goes out
    /// exactly as the player saw it.
    /// </summary>
    public void WriteItem<THeader>(Func<int, THeader> header, string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        WriteLine(ToJson(header(bytes.Length)));
        WriteLine(bytes);
    }

    /// <param name="isServerErrorTemporary">
    /// Whether a 5xx answer gets its own error, so the caller can try again later. A report keeps the plain refusal: the
    /// player decides about a retry, and its text is the same.
    /// </param>
    public async Task<Result> PostAsync(bool isServerErrorTemporary, CancellationToken cancellationToken)
    {
        try
        {
            using ByteArrayContent content = new(_body.WrittenSpan.ToArray());
            content.Headers.ContentType = new MediaTypeHeaderValue(EnvelopeMediaType);
            using HttpRequestMessage request = new(HttpMethod.Post, _envelopeUri) { Content = content };
            request.Headers.Add("X-Sentry-Auth", $"Sentry sentry_version=7, sentry_client={ClientName}, sentry_key={_publicKey}");

            using HttpResponseMessage response = await _httpClient.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

            return response.StatusCode switch
            {
                HttpStatusCode.TooManyRequests => Result.Failure(DomainErrors.ErrorReport.LimitReached),
                _ when response.IsSuccessStatusCode => Result.Success(),
                >= HttpStatusCode.InternalServerError when isServerErrorTemporary =>
                    Result.Failure(DomainErrors.ErrorReport.ServerError((int)response.StatusCode)),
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

    public static byte[] ToJson<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);

    /// <param name="httpClient">It must not follow redirects: the envelope goes to this one address only.</param>
    /// <param name="dsn">The address of the Sentry project, <c>https://{public key}@{host}/{project id}</c>.</param>
    public SentryEnvelope(HttpClient httpClient, Uri dsn)
    {
        _httpClient = httpClient;
        _envelopeUri = new Uri($"{dsn.GetLeftPart(UriPartial.Scheme)}{dsn.Authority}/api{dsn.AbsolutePath}/envelope/");
        _publicKey = dsn.UserInfo;
    }

    private void WriteLine(byte[] bytes)
    {
        _body.Write(bytes);
        _body.Write("\n"u8);
    }
}
