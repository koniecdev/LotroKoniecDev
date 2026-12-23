using System.Net;
using System.Net.Http.Headers;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.TranslationFileSyncing;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;

namespace LotroKoniecDev.Infrastructure.Network;

/// <summary>
/// Downloads the Polish translation file from the TMS. It sends <c>If-None-Match</c>, so an unchanged
/// file comes back as a 304 instead of the whole body.
/// The endpoint arrives already resolved by rel (ADR-0041, #611); this type knows no route.
/// A body is accepted only when its hash matches the server's ETag
/// (<see cref="TranslationFileContentIntegrity"/>). A damaged or altered file is refused here and the
/// sync falls back to the cached copy (#391).
/// </summary>
/// <remarks>
/// <see cref="HttpClient.Timeout"/> limits the connection with the first answer, and then every silence
/// inside the body, so a dead server never holds the launch. A body that keeps coming on a slow line may
/// take up to <see cref="DownloadTimeLimit"/> (#1381).
/// </remarks>
public sealed class TranslationFileDownloader : ITranslationFileDownloader
{
    /// <summary>
    /// The largest body we download (#394), counted after decompression, so a hostile or broken server
    /// cannot use up our memory. A complete Polish file is estimated at 91 to 110 MiB. A higher cap waits
    /// for #1720: today the whole body is held in memory, and the desktop app is a 32-bit process.
    /// </summary>
    public const long MaxResponseContentBytes = 128 * 1024 * 1024;

    /// <summary>Owner decision of 2026-12-23 on #1381: „Graj” waits for a slow file for up to 10 minutes.</summary>
    internal static readonly TimeSpan DownloadTimeLimit = TimeSpan.FromMinutes(10);

    private readonly HttpClient _httpClient;
    private readonly TimeProvider _timeProvider;

    public async Task<Result<TranslationFileFetchResult>> FetchAsync(
        Uri endpoint, string? currentETag, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endpoint);

        try
        {
            using HttpRequestMessage request = new(HttpMethod.Get, endpoint);
            // The stored value comes from a file on disk, so it goes through the typed header API, not
            // TryAddWithoutValidation (#397). A value that does not parse as an ETag is dropped, and
            // the fetch becomes a full download.
            if (!string.IsNullOrEmpty(currentETag)
                && EntityTagHeaderValue.TryParse(currentETag, out EntityTagHeaderValue? cachedETag))
            {
                request.Headers.IfNoneMatch.Add(cachedETag);
            }

            using CancellationTokenSource timeLimit = new(DownloadTimeLimit, _timeProvider);
            using CancellationTokenSource limits = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeLimit.Token);

            // ResponseHeadersRead lets the size limit run before HttpClient buffers the body. It also
            // takes the body read out of HttpClient.Timeout, so the content applies that timeout itself.
            using HttpResponseMessage response = await _httpClient.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, limits.Token);

            if (response.StatusCode == HttpStatusCode.NotModified)
            {
                return Result.Success(TranslationFileFetchResult.NotModified());
            }

            response.EnsureSuccessStatusCode();

            using TranslationServerContent serverContent = new(response.Content, _httpClient.Timeout, _timeProvider);
            Maybe<string> body = await BoundedResponseReader.TryReadAsStringAsync(
                serverContent, MaxResponseContentBytes, limits.Token);
            if (body.HasNoValue)
            {
                return Result.Failure<TranslationFileFetchResult>(
                    DomainErrors.TranslationFileSync.ResponseTooLarge(MaxResponseContentBytes));
            }

            string content = body.Value;
            string eTag = response.Headers.ETag?.ToString() ?? string.Empty;

            if (!TranslationFileContentIntegrity.Matches(content, eTag))
            {
                return Result.Failure<TranslationFileFetchResult>(DomainErrors.TranslationFileSync.IntegrityCheckFailed(
                    "the response body does not match the server's ETag content hash."));
            }

            return Result.Success(TranslationFileFetchResult.Modified(content, eTag));
        }
        catch (HttpRequestException ex)
        {
            return Result.Failure<TranslationFileFetchResult>(DomainErrors.TranslationFileSync.NetworkError(ex.Message));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Result.Failure<TranslationFileFetchResult>(DomainErrors.TranslationFileSync.NetworkError("The request timed out."));
        }
    }

    public TranslationFileDownloader(HttpClient httpClient)
        : this(httpClient, TimeProvider.System)
    {
    }

    internal TranslationFileDownloader(HttpClient httpClient, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _httpClient = httpClient;
        _timeProvider = timeProvider;
    }
}
