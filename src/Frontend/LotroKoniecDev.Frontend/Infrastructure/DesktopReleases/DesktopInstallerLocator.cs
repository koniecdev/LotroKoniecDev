using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace LotroKoniecDev.Frontend.Infrastructure.DesktopReleases;

/// <summary>
/// Finds the newest signed desktop installer on GitHub for the download button (#1650). It looks only when
/// someone clicks, keeps the answer in memory for about 10 minutes, and keeps the last good address after a
/// failed lookup. No database and no background job (owner decision 2 of 2026-12-15). One process-wide
/// answer, the same for every visitor, so it is no per-visitor state.
/// </summary>
/// <remarks>
/// No HybridCache: one key with one expiry would lose the last good address after 10 minutes, and could not
/// hold the wait after a failure. GitHub allows 60 anonymous calls an hour per address, so at most one lookup
/// runs at a time, and a failed one waits before the next.
/// </remarks>
internal sealed partial class DesktopInstallerLocator
{
    public const string HttpClientName = "GitHubReleases";

    private const string GitHubJsonMediaType = "application/vnd.github+json";

    private const string RateLimitRemainingHeader = "x-ratelimit-remaining";

    private const string RateLimitResetHeader = "x-ratelimit-reset";

    public static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(10);

    public static readonly TimeSpan WaitAfterFailure = TimeSpan.FromMinutes(1);

    public static readonly TimeSpan LongestWait = TimeSpan.FromHours(1);

    public static readonly TimeSpan LookupTimeLimit = TimeSpan.FromSeconds(10);

    private static readonly long LastValidUnixSecond = DateTimeOffset.MaxValue.ToUnixTimeSeconds();

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly TimeProvider _timeProvider;
    private readonly CancellationToken _applicationStopped;
    private readonly ILogger<DesktopInstallerLocator> _logger;
    private readonly SemaphoreSlim _lookupGate = new(1, 1);

    /// <summary>Replaced whole, so a read outside the gate never sees half of an update.</summary>
    private LookupState _state = LookupState.Initial;

    /// <returns>GitHub's address of the installer, or <c>null</c> when no lookup has found one yet.</returns>
    public async Task<Uri?> FindInstallerAsync(CancellationToken cancellationToken)
    {
        LookupState state = Volatile.Read(ref _state);
        if (_timeProvider.GetUtcNow() < state.NextLookupAt)
        {
            return state.InstallerUri;
        }

        if (state.InstallerUri is not null)
        {
            // A visitor who can get an address now never waits behind another visitor's lookup.
            if (!await _lookupGate.WaitAsync(TimeSpan.Zero, cancellationToken))
            {
                return state.InstallerUri;
            }
        }
        else
        {
            await _lookupGate.WaitAsync(cancellationToken);
        }

        try
        {
            state = Volatile.Read(ref _state);
            if (_timeProvider.GetUtcNow() < state.NextLookupAt)
            {
                return state.InstallerUri;
            }

            LookupState next = await LookUpAsync(state);
            Volatile.Write(ref _state, next);
            return next.InstallerUri;
        }
        finally
        {
            _lookupGate.Release();
        }
    }

    /// <summary>
    /// GitHub's documented order: <c>retry-after</c> when it is sent; otherwise the reset time, but only when
    /// no call is left, because GitHub sends that header on every answer; otherwise one minute. Never less
    /// than a minute, even when the clocks disagree, and never more than an hour.
    /// </summary>
    internal static TimeSpan RateLimitWait(HttpResponseHeaders headers, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(headers);

        TimeSpan wait = WaitAfterFailure;
        if (headers.RetryAfter is { } retryAfter)
        {
            wait = retryAfter.Delta ?? (retryAfter.Date is { } retryAt ? retryAt - now : WaitAfterFailure);
        }
        else if (SingleHeaderValue(headers, RateLimitRemainingHeader) == "0"
                 && long.TryParse(
                     SingleHeaderValue(headers, RateLimitResetHeader),
                     NumberStyles.None,
                     CultureInfo.InvariantCulture,
                     out long resetSecond)
                 && resetSecond <= LastValidUnixSecond)
        {
            wait = DateTimeOffset.FromUnixTimeSeconds(resetSecond) - now;
        }

        return TimeSpan.FromTicks(Math.Clamp(wait.Ticks, WaitAfterFailure.Ticks, LongestWait.Ticks));
    }

    public DesktopInstallerLocator(
        IHttpClientFactory httpClientFactory,
        TimeProvider timeProvider,
        IHostApplicationLifetime applicationLifetime,
        ILogger<DesktopInstallerLocator> logger)
    {
        _httpClientFactory = httpClientFactory;
        _timeProvider = timeProvider;
        _applicationStopped = applicationLifetime.ApplicationStopped;
        _logger = logger;
    }

    /// <summary>
    /// Runs on the host's stop token, never the visitor's: a lookup cut short by one visitor who left would
    /// make the next visitor start another one. The time limit covers reading the body too.
    /// </summary>
    private async Task<LookupState> LookUpAsync(LookupState previous)
    {
        using CancellationTokenSource timeLimit = new(LookupTimeLimit, _timeProvider);
        using CancellationTokenSource lookupCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(timeLimit.Token, _applicationStopped);
        CancellationToken lookupToken = lookupCancellation.Token;

        try
        {
            HttpClient httpClient = _httpClientFactory.CreateClient(HttpClientName);
            using HttpRequestMessage request = new(HttpMethod.Get, DesktopReleaseRule.ReleasesListUri);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(GitHubJsonMediaType));

            using HttpResponseMessage response = await httpClient.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, lookupToken);

            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            {
                DateTimeOffset now = _timeProvider.GetUtcNow();
                return Failed(
                    previous,
                    RateLimitWait(response.Headers, now),
                    isOutage: false,
                    $"GitHub answered {(int)response.StatusCode}, which it uses for its rate limit");
            }

            if (!response.IsSuccessStatusCode)
            {
                int status = (int)response.StatusCode;
                return Failed(previous, WaitAfterFailure, isOutage: status >= 500, $"GitHub answered {status}");
            }

            if (await TryReadUtf8BodyAsync(response.Content, lookupToken) is not { } body)
            {
                return Failed(previous, WaitAfterFailure, isOutage: false, "the release list is too large");
            }

            if (!GitHubReleaseList.TryParse(body, out IReadOnlyList<PublishedRelease>? releases))
            {
                return Failed(previous, WaitAfterFailure, isOutage: false, "the answer is not GitHub's release list");
            }

            if (DesktopReleaseRule.FindNewestInstaller(releases) is not { } installer)
            {
                return Failed(
                    previous,
                    WaitAfterFailure,
                    isOutage: false,
                    "no signed desktop release is among the newest 100 releases");
            }

            return new LookupState(installer, _timeProvider.GetUtcNow() + FreshFor);
        }
        catch (OperationCanceledException) when (_applicationStopped.IsCancellationRequested)
        {
            return previous;
        }
        catch (OperationCanceledException)
        {
            return Failed(previous, WaitAfterFailure, isOutage: true, "GitHub did not answer within the time limit");
        }
        catch (HttpRequestException exception)
        {
            return Failed(previous, WaitAfterFailure, isOutage: true, $"the call failed: {exception.Message}");
        }
    }

    /// <summary>
    /// A Warning when it should never happen (a rate limit, an answer we cannot use) or when the button has
    /// nothing to offer; Information for an outage while the last good address is served (#977).
    /// </summary>
    private LookupState Failed(LookupState previous, TimeSpan wait, bool isOutage, string reason)
    {
        bool servesLastGood = previous.InstallerUri is not null;
        LogLookupFailed(
            _logger,
            isOutage && servesLastGood ? LogLevel.Information : LogLevel.Warning,
            reason,
            servesLastGood,
            wait);

        return previous with { NextLookupAt = _timeProvider.GetUtcNow() + wait };
    }

    /// <summary>
    /// The body as UTF-8, the only encoding JSON allows (RFC 8259), whatever charset the answer names: a name
    /// .NET does not know would throw out of <see cref="HttpContent.ReadAsStringAsync()"/>. <c>null</c> when
    /// the body is over the limit, also when GitHub sent no length or a false one.
    /// </summary>
    private static async Task<string?> TryReadUtf8BodyAsync(HttpContent content, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength > DesktopReleaseRule.MaxReleaseListBytes)
        {
            return null;
        }

        try
        {
            await content.LoadIntoBufferAsync(DesktopReleaseRule.MaxReleaseListBytes, cancellationToken);
        }
        catch (HttpRequestException exception) when (exception.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded)
        {
            return null;
        }

        byte[] body = await content.ReadAsByteArrayAsync(cancellationToken);
        int bomLength = body.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
        return Encoding.UTF8.GetString(body, bomLength, body.Length - bomLength);
    }

    private static string? SingleHeaderValue(HttpResponseHeaders headers, string name) =>
        headers.TryGetValues(name, out IEnumerable<string>? values) && values.ToArray() is [string value]
            ? value.Trim()
            : null;

    [LoggerMessage(
        EventId = 1,
        Message = "The lookup of the desktop installer on GitHub failed: {Reason}. Serves the last good address: {ServesLastGood}. Next lookup in {Wait}.")]
    private static partial void LogLookupFailed(
        ILogger logger, LogLevel level, string reason, bool servesLastGood, TimeSpan wait);

    private sealed record LookupState(Uri? InstallerUri, DateTimeOffset NextLookupAt)
    {
        public static readonly LookupState Initial = new(null, DateTimeOffset.MinValue);
    }
}
