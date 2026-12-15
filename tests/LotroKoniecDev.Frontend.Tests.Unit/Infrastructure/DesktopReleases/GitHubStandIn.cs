using System.Net;
using System.Text;
using System.Text.Json;

namespace LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.DesktopReleases;

/// <summary>
/// Stands in for GitHub's release list. It counts the calls, keeps the last request, and can hold a call open
/// until the test lets it answer.
/// </summary>
internal sealed class GitHubStandIn : HttpMessageHandler
{
    private int _calls;

    public Func<HttpResponseMessage> Answer { get; set; } = () => new HttpResponseMessage(HttpStatusCode.NotFound);

    /// <summary>When set, every call waits for it, or for its own token.</summary>
    public TaskCompletionSource? Hold { get; set; }

    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int Calls => Volatile.Read(ref _calls);

    public HttpRequestMessage? LastRequest { get; private set; }

    public CancellationToken LastToken { get; private set; }

    public HttpClient CreateClient() => new(this, disposeHandler: false);

    /// <summary>A list that holds a signed release for each tag, the way GitHub writes it.</summary>
    public static HttpResponseMessage ReleaseList(params string[] signedTags) => Json(ReleaseListJson(signedTags));

    public static string ReleaseListJson(params string[] signedTags) =>
        JsonSerializer.Serialize(signedTags.Select(tag => new
        {
            tag_name = tag,
            draft = false,
            prerelease = false,
            assets = new[] { "", ".sha256", ".sha256.sig" }.Select(suffix => new
            {
                name = $"{PublishedReleaseBuilder.InstallerName(tag)}{suffix}",
                browser_download_url = $"{PublishedReleaseBuilder.InstallerUri(tag).AbsoluteUri}{suffix}"
            })
        }));

    public static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    /// <summary>A body of the given size that names no length, as a chunked answer does.</summary>
    public static HttpResponseMessage Unsized(long bytes) => new(HttpStatusCode.OK)
    {
        Content = new UnsizedContent(bytes)
    };

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        LastRequest = request;
        LastToken = cancellationToken;
        Entered.TrySetResult();

        if (Hold is { } hold)
        {
            await hold.Task.WaitAsync(cancellationToken);
        }

        return Answer();
    }

    private sealed class UnsizedContent : HttpContent
    {
        private readonly long _bytes;

        public UnsizedContent(long bytes)
        {
            _bytes = bytes;
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            byte[] chunk = new byte[64 * 1024];
            Array.Fill(chunk, (byte)' ');
            for (long written = 0; written < _bytes; written += chunk.Length)
            {
                await stream.WriteAsync(chunk.AsMemory(0, (int)Math.Min(chunk.Length, _bytes - written)));
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
