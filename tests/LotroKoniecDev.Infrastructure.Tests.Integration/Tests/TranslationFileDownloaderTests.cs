using System.Net;
using System.Net.Http.Headers;
using System.Text;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Infrastructure.Network;
using LotroKoniecDev.Infrastructure.Tests.Integration.Shared;
using Microsoft.Extensions.Time.Testing;

namespace LotroKoniecDev.Infrastructure.Tests.Integration.Tests;

/// <summary>
/// The downloader over an in-memory stub handler, with no network. The hash comparison itself is
/// covered in <c>Tests.Unit/TranslationFileContentIntegrityTests</c>; these tests prove the
/// downloader applies it (#391), caps the body (#394) and keeps its time limits (#1381).
/// </summary>
public sealed class TranslationFileDownloaderTests
{
    private static readonly Uri Endpoint = new("https://tms.example.com/api/v1/translation-files/pl");
    private const string Content = "polish content";

    /// <summary>Independently computed (shell <c>shasum -a 256</c>), never via the code under test.</summary>
    private const string ContentHash = "579BDE6E87308282DEA0FCB1A3E8AF668BF6F558CC4545457C696EFB75F7FD18";

    private const string PolishContent = "Zażółć gęślą jaźń";

    /// <summary>Independently computed (shell <c>shasum -a 256</c>) over the UTF-8 bytes.</summary>
    private const string PolishContentHash = "BC5348FD7C2DD8BBF411F0B9268265F7C2E0D31EBF314695882B8170C7E1E9D7";

    /// <summary>Independently computed (shell <c>shasum -a 256</c>) over "polish content " plus the byte 0xE9.</summary>
    private const string InvalidUtf8ContentHash = "E140F7C67333A1A33122DC54346B931C5230220A033461264E9BCC514DA1CE12";

    private static readonly TimeSpan ClientTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task FetchAsync_BodyMatchingTheETagHash_ShouldReturnModifiedContent()
    {
        // Arrange
        using HttpResponseMessage response = OkResponse(Content, $"\"{ContentHash}\"");
        using HttpClient httpClient = new(new StubHttpMessageHandler(response));
        TranslationFileDownloader sut = new(httpClient);

        // Act
        Result<TranslationFileFetchResult> result = await sut.FetchAsync(Endpoint, null, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.IsModified.ShouldBeTrue();
        result.Value.Content.ShouldBe(Content);
        result.Value.ETag.ShouldBe($"\"{ContentHash}\"");
    }

    [Fact]
    public async Task FetchAsync_BodyNotMatchingTheETagHash_ShouldRejectTheDownload()
    {
        // Arrange: the served bytes do not hash to the advertised ETag (corruption or tampering).
        using HttpResponseMessage response = OkResponse("tampered body", $"\"{ContentHash}\"");
        using HttpClient httpClient = new(new StubHttpMessageHandler(response));
        TranslationFileDownloader sut = new(httpClient);

        // Act
        Result<TranslationFileFetchResult> result = await sut.FetchAsync(Endpoint, null, CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(DomainErrors.TranslationFileSync.IntegrityCheckFailedCode);
    }

    [Fact]
    public async Task FetchAsync_ResponseWithoutAnETag_ShouldRejectTheDownload()
    {
        // Arrange: no validator means no way to verify the body: fail closed.
        using HttpResponseMessage response = OkResponse(Content, eTag: null);
        using HttpClient httpClient = new(new StubHttpMessageHandler(response));
        TranslationFileDownloader sut = new(httpClient);

        // Act
        Result<TranslationFileFetchResult> result = await sut.FetchAsync(Endpoint, null, CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(DomainErrors.TranslationFileSync.IntegrityCheckFailedCode);
    }

    [Fact]
    public async Task FetchAsync_ResponseWithAWeakETag_ShouldRejectTheDownload()
    {
        // Arrange: a weak validator cannot guarantee byte equality, so it is as unverifiable as none.
        using HttpResponseMessage response = OkResponse(Content, eTag: null);
        response.Headers.ETag = new EntityTagHeaderValue($"\"{ContentHash}\"", isWeak: true);
        using HttpClient httpClient = new(new StubHttpMessageHandler(response));
        TranslationFileDownloader sut = new(httpClient);

        // Act
        Result<TranslationFileFetchResult> result = await sut.FetchAsync(Endpoint, null, CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(DomainErrors.TranslationFileSync.IntegrityCheckFailedCode);
    }

    [Fact]
    public async Task FetchAsync_ResponseDeclaringABodyOverTheSizeCap_ShouldRejectTheDownload()
    {
        // Arrange: a Content-Length above the cap (#394) must be refused before any body byte is
        // read.
        using HttpResponseMessage response = OkResponse(Content, $"\"{ContentHash}\"");
        response.Content.Headers.ContentLength = TranslationFileDownloader.MaxResponseContentBytes + 1;
        using HttpClient httpClient = new(new StubHttpMessageHandler(response));
        TranslationFileDownloader sut = new(httpClient);

        // Act
        Result<TranslationFileFetchResult> result = await sut.FetchAsync(Endpoint, null, CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(DomainErrors.TranslationFileSync.ResponseTooLargeCode);
    }

    [Fact]
    public async Task FetchAsync_UndeclaredBodyStreamingPastTheSizeCap_ShouldRejectTheDownload()
    {
        // Arrange: no Content-Length, and the body overruns the cap while streaming: the buffer
        // limit must cut it off.
        using HttpResponseMessage response = new(HttpStatusCode.OK)
        {
            Content = new UndeclaredLengthContent(TranslationFileDownloader.MaxResponseContentBytes + 1)
        };
        using HttpClient httpClient = new(new StubHttpMessageHandler(response));
        TranslationFileDownloader sut = new(httpClient);

        // Act
        Result<TranslationFileFetchResult> result = await sut.FetchAsync(Endpoint, null, CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(DomainErrors.TranslationFileSync.ResponseTooLargeCode);
    }

    [Fact]
    public async Task FetchAsync_BodyThatStallsPastTheClientTimeout_ShouldFailAsTimedOutInsteadOfHanging()
    {
        // Arrange: ResponseHeadersRead moves the body read out of HttpClient.Timeout, so the
        // downloader must apply the timeout itself, or a stalling server hangs the launch.
        using HttpResponseMessage response = new(HttpStatusCode.OK) { Content = new StallingContent() };
        using HttpClient httpClient = new(new StubHttpMessageHandler(response));
        httpClient.Timeout = TimeSpan.FromMilliseconds(250);
        TranslationFileDownloader sut = new(httpClient);

        // Act
        Result<TranslationFileFetchResult> result = await sut.FetchAsync(Endpoint, null, CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("TranslationFileSync.NetworkError");
    }

    [Fact]
    public async Task FetchAsync_AServerThatNeverAnswers_ShouldFailAsTimedOutAfterTheClientTimeout()
    {
        // Arrange
        using SilentHttpMessageHandler handler = new();
        using HttpClient httpClient = new(handler) { Timeout = TimeSpan.FromMilliseconds(250) };
        TranslationFileDownloader sut = new(httpClient);

        // Act
        Result<TranslationFileFetchResult> result = await sut.FetchAsync(Endpoint, null, CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("TranslationFileSync.NetworkError");
    }

    [Fact]
    public async Task FetchAsync_ASlowBodyThatKeepsComing_ShouldDownloadItPastTheClientTimeout()
    {
        // Arrange: a part every 9 seconds, so the whole body takes over two minutes.
        FakeTimeProvider clock = new();
        SteppedBodyContent body = new();
        using HttpResponseMessage response = SteppedResponse(body);
        using HttpClient httpClient = new(new StubHttpMessageHandler(response)) { Timeout = ClientTimeout };
        TranslationFileDownloader sut = new(httpClient, clock);

        // Act
        Task<Result<TranslationFileFetchResult>> fetch = sut.FetchAsync(Endpoint, null, CancellationToken.None);
        foreach (byte part in Encoding.UTF8.GetBytes(Content))
        {
            await body.WaitForReadAsync();
            clock.Advance(TimeSpan.FromSeconds(9));
            body.Send(part);
        }

        await body.WaitForReadAsync();
        body.End();
        Result<TranslationFileFetchResult> result = await fetch;

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Content.ShouldBe(Content);
    }

    [Fact]
    public async Task FetchAsync_ABodyThatGoesSilentInTheMiddle_ShouldFailAsTimedOutAfterTheClientTimeout()
    {
        // Arrange
        FakeTimeProvider clock = new();
        SteppedBodyContent body = new();
        using HttpResponseMessage response = SteppedResponse(body);
        using HttpClient httpClient = new(new StubHttpMessageHandler(response)) { Timeout = ClientTimeout };
        TranslationFileDownloader sut = new(httpClient, clock);

        // Act
        Task<Result<TranslationFileFetchResult>> fetch = sut.FetchAsync(Endpoint, null, CancellationToken.None);
        await body.WaitForReadAsync();
        body.Send((byte)'p');
        await body.WaitForReadAsync();
        clock.Advance(ClientTimeout);
        Result<TranslationFileFetchResult> result = await fetch.WaitAsync(TimeSpan.FromSeconds(30));

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("TranslationFileSync.NetworkError");
    }

    [Fact]
    public async Task FetchAsync_ABodyThatKeepsComingForTenMinutes_ShouldFailAsTimedOutThenAndNotBefore()
    {
        // Arrange
        FakeTimeProvider clock = new();
        SteppedBodyContent body = new();
        using HttpResponseMessage response = SteppedResponse(body);
        using HttpClient httpClient = new(new StubHttpMessageHandler(response)) { Timeout = ClientTimeout };
        TranslationFileDownloader sut = new(httpClient, clock);

        // Act: 66 parts of 9 seconds are 9 minutes 54 seconds.
        Task<Result<TranslationFileFetchResult>> fetch = sut.FetchAsync(Endpoint, null, CancellationToken.None);
        for (int part = 0; part < 66; part++)
        {
            await body.WaitForReadAsync();
            clock.Advance(TimeSpan.FromSeconds(9));
            body.Send((byte)'p');
        }

        await body.WaitForReadAsync();
        bool endedBefore = fetch.IsCompleted;
        clock.Advance(TimeSpan.FromSeconds(6));
        Result<TranslationFileFetchResult> result = await fetch.WaitAsync(TimeSpan.FromSeconds(30));

        // Assert
        endedBefore.ShouldBeFalse();
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("TranslationFileSync.NetworkError");
    }

    [Fact]
    public async Task FetchAsync_TheCallerCancelsBeforeTheAnswer_ShouldThrowTheCancelInsteadOfReportingATimeout()
    {
        // Arrange
        using CancellationTokenSource caller = new();
        using SilentHttpMessageHandler handler = new();
        using HttpClient httpClient = new(handler);
        TranslationFileDownloader sut = new(httpClient);

        // Act
        Task<Result<TranslationFileFetchResult>> fetch = sut.FetchAsync(Endpoint, null, caller.Token);
        await caller.CancelAsync();

        // Assert: a "timeout" would make the caller go on with the earlier file.
        await Should.ThrowAsync<OperationCanceledException>(() => fetch);
    }

    [Fact]
    public async Task FetchAsync_TheCallerCancelsInTheMiddleOfTheBody_ShouldThrowTheCancelInsteadOfReportingATimeout()
    {
        // Arrange
        using CancellationTokenSource caller = new();
        SteppedBodyContent body = new();
        using HttpResponseMessage response = SteppedResponse(body);
        using HttpClient httpClient = new(new StubHttpMessageHandler(response));
        TranslationFileDownloader sut = new(httpClient);

        // Act
        Task<Result<TranslationFileFetchResult>> fetch = sut.FetchAsync(Endpoint, null, caller.Token);
        await body.WaitForReadAsync();
        body.Send((byte)'p');
        await body.WaitForReadAsync();
        await caller.CancelAsync();

        // Assert
        await Should.ThrowAsync<OperationCanceledException>(() => fetch);
    }

    [Fact]
    public async Task FetchAsync_WellFormedCachedETag_ShouldSendItAsTheIfNoneMatchHeader()
    {
        // Arrange: the sidecar value parses as an ETag, so the conditional header goes out through
        // the typed API (#397).
        using HttpResponseMessage response = OkResponse(Content, $"\"{ContentHash}\"");
        StubHttpMessageHandler handler = new(response);
        using HttpClient httpClient = new(handler);
        TranslationFileDownloader sut = new(httpClient);

        // Act
        Result<TranslationFileFetchResult> result = await sut.FetchAsync(Endpoint, "\"cached-etag\"", CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        handler.LastRequest.ShouldNotBeNull();
        handler.LastRequest.Headers.IfNoneMatch.Single().Tag.ShouldBe("\"cached-etag\"");
    }

    [Theory]
    [InlineData("\"etag\"\r\nX-Injected: attack")]
    [InlineData("etag-without-quotes")]
    public async Task FetchAsync_MalformedCachedETag_ShouldFetchTheFullFileWithoutTheConditionalHeader(string malformedETag)
    {
        // Arrange: a sidecar value that does not parse as an ETag must never reach the wire; the
        // fetch becomes a full download (#397).
        using HttpResponseMessage response = OkResponse(Content, $"\"{ContentHash}\"");
        StubHttpMessageHandler handler = new(response);
        using HttpClient httpClient = new(handler);
        TranslationFileDownloader sut = new(httpClient);

        // Act
        Result<TranslationFileFetchResult> result = await sut.FetchAsync(Endpoint, malformedETag, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.IsModified.ShouldBeTrue();
        result.Value.Content.ShouldBe(Content);
        handler.LastRequest.ShouldNotBeNull();
        handler.LastRequest.Headers.IfNoneMatch.ShouldBeEmpty();
    }

    [Fact]
    public async Task FetchAsync_ShouldRequestTheResolvedEndpointVerbatim()
    {
        // Arrange: the endpoint arrives already resolved from discovery, so the downloader appends
        // nothing to it (#611).
        Uri movedEndpoint = new("https://tms.example.com/downloads/pl.txt");
        using HttpResponseMessage response = OkResponse(Content, $"\"{ContentHash}\"");
        StubHttpMessageHandler handler = new(response);
        using HttpClient httpClient = new(handler);
        TranslationFileDownloader sut = new(httpClient);

        // Act
        Result<TranslationFileFetchResult> result = await sut.FetchAsync(movedEndpoint, null, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        handler.LastRequest.ShouldNotBeNull();
        handler.LastRequest.RequestUri.ShouldBe(movedEndpoint);
    }

    [Theory]
    [InlineData(HttpStatusCode.Found)]
    [InlineData(HttpStatusCode.MovedPermanently)]
    [InlineData(HttpStatusCode.TemporaryRedirect)]
    public async Task FetchAsync_RedirectResponse_ShouldBeRejectedRatherThanFollowedOffTheOrigin(HttpStatusCode status)
    {
        // Arrange: the resolved endpoint was checked to be on the configured origin, and a 302 would
        // walk around that check: the redirect target would serve both the body and the ETag that
        // hashes it. The TMS client has redirects off (#611), so a 3xx is a failure.
        using HttpResponseMessage response = new(status);
        response.Headers.Location = new Uri("https://evil.example.com/api/v1/translation-files/pl");
        using HttpClient httpClient = new(new StubHttpMessageHandler(response));
        TranslationFileDownloader sut = new(httpClient);

        // Act
        Result<TranslationFileFetchResult> result = await sut.FetchAsync(Endpoint, null, CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("TranslationFileSync.NetworkError");
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task FetchAsync_RefusedOrFailedResponse_ShouldReturnANetworkFailure(HttpStatusCode status)
    {
        // Arrange: the download budget's 429 (#697) must end the way an outage behind the proxy does, so
        // the launch goes on with the local file (spec 0001 Q5).
        using HttpResponseMessage response = new(status);
        using HttpClient httpClient = new(new StubHttpMessageHandler(response));
        TranslationFileDownloader sut = new(httpClient);

        // Act
        Result<TranslationFileFetchResult> result = await sut.FetchAsync(Endpoint, "\"cached-etag\"", CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("TranslationFileSync.NetworkError");
    }

    [Fact]
    public async Task FetchAsync_NotModifiedResponse_ShouldReportTheCachedCopyCurrentWithoutAnyCheck()
    {
        // Arrange: a 304 carries no body, so there is nothing to verify.
        using HttpResponseMessage response = new(HttpStatusCode.NotModified);
        using HttpClient httpClient = new(new StubHttpMessageHandler(response));
        TranslationFileDownloader sut = new(httpClient);

        // Act
        Result<TranslationFileFetchResult> result = await sut.FetchAsync(Endpoint, "\"cached-etag\"", CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.IsModified.ShouldBeFalse();
    }

    [Theory]
    [InlineData("utf8")]
    [InlineData("bogus")]
    [InlineData("utf-7")]
    public async Task FetchAsync_BodyNamingACharsetDotNetCannotUse_ShouldReadItAsUtf8AndStillMatchTheETagHash(string charset)
    {
        // Arrange: #972. A proxy can rewrite the header. The UTF-8 read must keep the exact bytes the
        // ETag hash covers, so the file is accepted just as it is under "utf-8".
        using HttpResponseMessage response = BytesResponse(
            Encoding.UTF8.GetBytes(PolishContent), charset, $"\"{PolishContentHash}\"");
        using HttpClient httpClient = new(new StubHttpMessageHandler(response));
        TranslationFileDownloader sut = new(httpClient);

        // Act
        Result<TranslationFileFetchResult> result = await sut.FetchAsync(Endpoint, null, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.IsModified.ShouldBeTrue();
        result.Value.Content.ShouldBe(PolishContent);
    }

    [Fact]
    public async Task FetchAsync_BodyThatIsNotUtf8UnderAnUnknownCharset_ShouldRejectTheDownloadInsteadOfThrowing()
    {
        // Arrange: the ETag is the hash of these exact bytes, but 0xE9 alone is not UTF-8. The UTF-8 read
        // turns it into U+FFFD, so the text no longer hashes to the ETag and the sync keeps the cached
        // copy. A fallback read can never let changed text through the integrity check.
        using HttpResponseMessage response = BytesResponse(
            [.. Encoding.ASCII.GetBytes("polish content "), 0xE9], "bogus", $"\"{InvalidUtf8ContentHash}\"");
        using HttpClient httpClient = new(new StubHttpMessageHandler(response));
        TranslationFileDownloader sut = new(httpClient);

        // Act
        Result<TranslationFileFetchResult> result = await sut.FetchAsync(Endpoint, null, CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(DomainErrors.TranslationFileSync.IntegrityCheckFailedCode);
    }

    [Fact]
    public void Constructor_NullHttpClient_ShouldThrow()
    {
        // Act
        Action act = () => _ = new TranslationFileDownloader(null!);

        // Assert
        act.ShouldThrow<ArgumentNullException>().ParamName.ShouldBe("httpClient");
    }

    [Fact]
    public void Constructor_NullTimeProvider_ShouldThrow()
    {
        // Arrange
        using HttpClient httpClient = new();

        // Act
        Action act = () => _ = new TranslationFileDownloader(httpClient, null!);

        // Assert
        act.ShouldThrow<ArgumentNullException>().ParamName.ShouldBe("timeProvider");
    }

    [Fact]
    public async Task FetchAsync_ABodyDisposedBeforeTheRead_ShouldNotBlameADamagedAnswer()
    {
        // Arrange: a disposed stream is a bug of ours, so the text for the log must not say the server sent bad bytes.
        MemoryStream body = new(Encoding.UTF8.GetBytes(Content));
        using HttpResponseMessage response = new(HttpStatusCode.OK) { Content = new StreamContent(body) };
        response.Headers.ETag = new EntityTagHeaderValue($"\"{ContentHash}\"");
        await body.DisposeAsync();
        using HttpClient httpClient = new(new StubHttpMessageHandler(response));
        TranslationFileDownloader sut = new(httpClient);

        // Act
        Result<TranslationFileFetchResult> result = await sut.FetchAsync(Endpoint, null, CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("TranslationFileSync.NetworkError");
        result.Error.Message.ShouldNotContain("damaged");
    }

    [Fact]
    public async Task FetchAsync_ABodyThatNeverOpens_ShouldFailAsTimedOutAfterTheClientTimeout()
    {
        // Arrange: the stub answers at once, so the fetch already waits for the body when the clock moves.
        FakeTimeProvider clock = new();
        using HttpResponseMessage response = new(HttpStatusCode.OK) { Content = new StallingContent() };
        using HttpClient httpClient = new(new StubHttpMessageHandler(response)) { Timeout = ClientTimeout };
        TranslationFileDownloader sut = new(httpClient, clock);

        // Act: the real wait is shorter than the ten seconds after which the stalling body gives up by itself.
        Task<Result<TranslationFileFetchResult>> fetch = sut.FetchAsync(Endpoint, null, CancellationToken.None);
        clock.Advance(ClientTimeout);
        Result<TranslationFileFetchResult> result = await fetch.WaitAsync(TimeSpan.FromSeconds(5));

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("TranslationFileSync.NetworkError");
    }

    [Fact]
    public async Task FetchAsync_BodyInAnotherCharsetThatItNames_ShouldDecodeItByThatCharset()
    {
        // Arrange: the ETag is the hash of the text in UTF-8, so only the right decoding gives a file that matches it.
        using HttpResponseMessage response = BytesResponse(
            Encoding.Unicode.GetBytes(PolishContent), "utf-16", $"\"{PolishContentHash}\"");
        using HttpClient httpClient = new(new StubHttpMessageHandler(response));
        TranslationFileDownloader sut = new(httpClient);

        // Act
        Result<TranslationFileFetchResult> result = await sut.FetchAsync(Endpoint, null, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Content.ShouldBe(PolishContent);
    }

    private static HttpResponseMessage SteppedResponse(SteppedBodyContent body)
    {
        HttpResponseMessage response = new(HttpStatusCode.OK) { Content = body };
        response.Headers.ETag = new EntityTagHeaderValue($"\"{ContentHash}\"");
        return response;
    }

    private static HttpResponseMessage BytesResponse(byte[] body, string charset, string eTag)
    {
        HttpResponseMessage response = new(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(body)
            {
                Headers = { ContentType = new MediaTypeHeaderValue("text/plain") { CharSet = charset } }
            }
        };
        response.Headers.ETag = new EntityTagHeaderValue(eTag);
        return response;
    }

    private static HttpResponseMessage OkResponse(string body, string? eTag)
    {
        HttpResponseMessage response = new(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "text/plain")
        };

        if (eTag is not null)
        {
            response.Headers.ETag = new EntityTagHeaderValue(eTag);
        }

        return response;
    }
}
