using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.Infrastructure.Network;
using LotroKoniecDev.Infrastructure.Tests.Integration.Shared;

namespace LotroKoniecDev.Infrastructure.Tests.Integration.Tests;

/// <summary>
/// The CLI's discovery adapter over an in-memory stub handler, with no network. It pins what the
/// resolver's tests cannot see: the root is requested at the configured base URL, the vendor media
/// type is asked for (without it the server sends no links), and a body that is not the service
/// document becomes a failure instead of throwing.
/// </summary>
public sealed class TranslationSystemDiscoveryClientTests
{
    private const string BaseUrl = "https://tms.example.com";

    private const string DownloadHref = "https://tms.example.com/api/v1/translation-files/pl";

    private const string ServiceDocument = """
        {
          "name": "LotroKoniecDev.TranslationSystem",
          "links": [
            { "href": "https://tms.example.com/", "rel": "self", "method": "GET" },
            { "href": "https://tms.example.com/api/v1/translation-files/pl", "rel": "translation-file", "method": "GET" }
          ]
        }
        """;

    [Fact]
    public async Task FetchLinksAsync_ServiceDocument_ShouldReturnEveryAdvertisedLink()
    {
        // Arrange
        using HttpResponseMessage response = JsonResponse(ServiceDocument);
        using HttpClient httpClient = new(new StubHttpMessageHandler(response));
        TranslationSystemDiscoveryClient sut = new(httpClient);

        // Act
        Result<IReadOnlyList<DiscoveredLink>> result = await sut.FetchLinksAsync(BaseUrl, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Count.ShouldBe(2);
        result.Value.ShouldContain(link =>
            link.Rel == "translation-file"
            && link.Href == "https://tms.example.com/api/v1/translation-files/pl"
            && link.Method == "GET");
    }

    [Fact]
    public async Task FetchLinksAsync_ShouldRequestTheRootAndNegotiateTheHateoasMediaType()
    {
        // Arrange: links are opt-in. A request that does not accept the vendor media type gets no
        // links at all, which would strip the CLI of every entry point.
        using HttpResponseMessage response = JsonResponse(ServiceDocument);
        StubHttpMessageHandler handler = new(response);
        using HttpClient httpClient = new(handler);
        TranslationSystemDiscoveryClient sut = new(httpClient);

        // Act
        Result<IReadOnlyList<DiscoveredLink>> result = await sut.FetchLinksAsync($"{BaseUrl}/", CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        handler.LastRequest.ShouldNotBeNull();
        handler.LastRequest.RequestUri.ShouldBe(new Uri($"{BaseUrl}/"));
        handler.LastRequest.Headers.Accept.ShouldContain(header => header.MediaType == MediaTypes.HateoasJson);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task FetchLinksAsync_RefusedOrFailedResponse_ShouldReturnANetworkFailure(HttpStatusCode status)
    {
        // Arrange: a 429 is the outage path too, so the resolver falls back to the saved endpoint (#697)
        using HttpResponseMessage response = new(status);
        using HttpClient httpClient = new(new StubHttpMessageHandler(response));
        TranslationSystemDiscoveryClient sut = new(httpClient);

        // Act
        Result<IReadOnlyList<DiscoveredLink>> result = await sut.FetchLinksAsync(BaseUrl, CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("TranslationFileSync.NetworkError");
    }

    [Theory]
    [InlineData("<html><body>502 Bad Gateway</body></html>")]
    [InlineData("{\"name\":\"LotroKoniecDev.TranslationSystem\"}")]
    public async Task FetchLinksAsync_BodyThatIsNotAServiceDocument_ShouldFailInsteadOfThrowing(string body)
    {
        // Arrange: a proxy error page or a link-less payload is a failed discovery, not a crash.
        using HttpResponseMessage response = JsonResponse(body);
        using HttpClient httpClient = new(new StubHttpMessageHandler(response));
        TranslationSystemDiscoveryClient sut = new(httpClient);

        // Act
        Result<IReadOnlyList<DiscoveredLink>> result = await sut.FetchLinksAsync(BaseUrl, CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("TranslationFileSync.NetworkError");
    }

    [Fact]
    public async Task FetchLinksAsync_ABodyBuiltFromTheRealLinkDto_ShouldStillParse()
    {
        // Arrange: the CLI re-types the link envelope (it must not link the TMS side), so the wire
        // contract has two definitions. Serializing the server's own LinkDto with ASP.NET's web
        // defaults is the drift guard: rename or re-case a member there and this fails, instead of
        // every installed CLI quietly seeing an empty link set.
        string body = JsonSerializer.Serialize(
            new { name = "LotroKoniecDev.TranslationSystem", links = new[] { new LinkDto(DownloadHref, "translation-file", "GET") } },
            new JsonSerializerOptions(JsonSerializerDefaults.Web));

        using HttpResponseMessage response = JsonResponse(body);
        using HttpClient httpClient = new(new StubHttpMessageHandler(response));
        TranslationSystemDiscoveryClient sut = new(httpClient);

        // Act
        Result<IReadOnlyList<DiscoveredLink>> result = await sut.FetchLinksAsync(BaseUrl, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldHaveSingleItem();
        result.Value[0].ShouldBe(new DiscoveredLink(DownloadHref, "translation-file", "GET"));
    }

    [Theory]
    [InlineData(HttpStatusCode.Found)]
    [InlineData(HttpStatusCode.MovedPermanently)]
    [InlineData(HttpStatusCode.TemporaryRedirect)]
    public async Task FetchLinksAsync_RedirectResponse_ShouldNotBeTreatedAsASuccessfulDocument(HttpStatusCode status)
    {
        // Arrange: the TMS client has redirects off (#611): a 3xx that would carry the CLI to another
        // origin must be a failed discovery, never a document to trust.
        using HttpResponseMessage response = new(status);
        response.Headers.Location = new Uri("https://evil.example.com/api/v1/translation-files/pl");
        using HttpClient httpClient = new(new StubHttpMessageHandler(response));
        TranslationSystemDiscoveryClient sut = new(httpClient);

        // Act
        Result<IReadOnlyList<DiscoveredLink>> result = await sut.FetchLinksAsync(BaseUrl, CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("TranslationFileSync.NetworkError");
    }

    [Fact]
    public async Task FetchLinksAsync_ResponseLargerThanTheCap_ShouldBeRejectedBeforeItIsRead()
    {
        // Arrange: a hostile or broken server must not use up our memory (#394); the service document
        // is a few KB of links.
        using HttpResponseMessage response = JsonResponse(ServiceDocument);
        response.Content.Headers.ContentLength = TranslationSystemDiscoveryClient.MaxResponseContentBytes + 1;
        using HttpClient httpClient = new(new StubHttpMessageHandler(response));
        TranslationSystemDiscoveryClient sut = new(httpClient);

        // Act
        Result<IReadOnlyList<DiscoveredLink>> result = await sut.FetchLinksAsync(BaseUrl, CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(DomainErrors.TranslationFileSync.ResponseTooLargeCode);
    }

    [Fact]
    public async Task FetchLinksAsync_BodyThatStallsPastTheClientTimeout_ShouldFailAsTimedOutInsteadOfHanging()
    {
        // Arrange
        using HttpResponseMessage response = new(HttpStatusCode.OK) { Content = new StallingContent() };
        using HttpClient httpClient = new(new StubHttpMessageHandler(response)) { Timeout = TimeSpan.FromMilliseconds(250) };
        TranslationSystemDiscoveryClient sut = new(httpClient);

        // Act
        Result<IReadOnlyList<DiscoveredLink>> result = await sut.FetchLinksAsync(BaseUrl, CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("TranslationFileSync.NetworkError");
    }

    [Fact]
    public async Task FetchLinksAsync_ADocumentThatKeepsComingPastTheClientTimeout_ShouldFailAsTimedOut()
    {
        // Arrange: a part every 50 ms is no silence, so only the limit on the whole document can end it. The
        // whole document would take over ten seconds and then parse.
        SteppedBodyContent body = new();
        using HttpResponseMessage response = new(HttpStatusCode.OK) { Content = body };
        using HttpClient httpClient = new(new StubHttpMessageHandler(response)) { Timeout = TimeSpan.FromMilliseconds(500) };
        TranslationSystemDiscoveryClient sut = new(httpClient);

        // Act
        Task<Result<IReadOnlyList<DiscoveredLink>>> fetch = sut.FetchLinksAsync(BaseUrl, CancellationToken.None);
        foreach (byte part in Encoding.UTF8.GetBytes(ServiceDocument))
        {
            body.Send(part);
            await Task.Delay(TimeSpan.FromMilliseconds(50));
            if (fetch.IsCompleted)
            {
                break;
            }
        }

        body.End();
        Result<IReadOnlyList<DiscoveredLink>> result = await fetch;

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("TranslationFileSync.NetworkError");
    }

    [Fact]
    public async Task FetchLinksAsync_AServerThatNeverAnswers_ShouldFailAsTimedOutAfterTheClientTimeout()
    {
        // Arrange
        using SilentHttpMessageHandler handler = new();
        using HttpClient httpClient = new(handler) { Timeout = TimeSpan.FromMilliseconds(250) };
        TranslationSystemDiscoveryClient sut = new(httpClient);

        // Act
        Result<IReadOnlyList<DiscoveredLink>> result = await sut.FetchLinksAsync(BaseUrl, CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("TranslationFileSync.NetworkError");
    }

    [Fact]
    public async Task FetchLinksAsync_TheCallerCancels_ShouldThrowTheCancelInsteadOfReportingATimeout()
    {
        // Arrange
        using CancellationTokenSource caller = new();
        using SilentHttpMessageHandler handler = new();
        using HttpClient httpClient = new(handler);
        TranslationSystemDiscoveryClient sut = new(httpClient);

        // Act
        Task<Result<IReadOnlyList<DiscoveredLink>>> fetch = sut.FetchLinksAsync(BaseUrl, caller.Token);
        await caller.CancelAsync();

        // Assert: a "timeout" would send the caller on to the saved address.
        await Should.ThrowAsync<OperationCanceledException>(() => fetch);
    }

    [Theory]
    [InlineData("utf8")]
    [InlineData("bogus")]
    [InlineData("utf-7")]
    public async Task FetchLinksAsync_DocumentNamingACharsetDotNetCannotUse_ShouldReadItAsUtf8(string charset)
    {
        // Arrange: #972. A proxy in front of the TMS can rewrite the header. Discovery must still find the
        // links instead of throwing up to the launch command.
        using HttpResponseMessage response = new(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes(ServiceDocument))
            {
                Headers = { ContentType = new MediaTypeHeaderValue(MediaTypes.HateoasJson) { CharSet = charset } }
            }
        };
        using HttpClient httpClient = new(new StubHttpMessageHandler(response));
        TranslationSystemDiscoveryClient sut = new(httpClient);

        // Act
        Result<IReadOnlyList<DiscoveredLink>> result = await sut.FetchLinksAsync(BaseUrl, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldContain(link => link.Rel == "translation-file" && link.Href == DownloadHref);
    }

    private static HttpResponseMessage JsonResponse(string body) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, MediaTypes.HateoasJson)
        };
}
