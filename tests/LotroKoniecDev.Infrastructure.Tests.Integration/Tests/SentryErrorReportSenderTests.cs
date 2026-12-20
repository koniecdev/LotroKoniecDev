using System.Net;
using System.Text;
using System.Text.Json;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Infrastructure.Network;
using LotroKoniecDev.Infrastructure.Tests.Integration.Shared;
using LotroKoniecDev.Primitives.Constants;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace LotroKoniecDev.Infrastructure.Tests.Integration.Tests;

/// <summary>One report on the wire, in Sentry's envelope format (ADR-0081 §3). No test sends to the real project.</summary>
public sealed class SentryErrorReportSenderTests
{
    private static readonly Uri Dsn = new("https://0123456789abcdef@o42.ingest.de.sentry.io/4242");

    private static readonly DateTimeOffset Now = new(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);

    private static readonly ErrorReportPayload Payload = new(
        new Guid("0f8fad5b-d9cb-469f-a165-70867728950e"),
        "{\n  \"message\": \"Zażółć gęślą jaźń\"\n}",
        "wiersz ż\nwiersz 2\n");

    [Fact]
    public async Task SendAsync_AReport_PostsOneEnvelopeToTheProjectsAddress()
    {
        // Arrange
        using HttpResponseMessage response = new(HttpStatusCode.OK);
        using StubHttpMessageHandler handler = new(response);

        // Act
        Result result = await Sut(handler).SendAsync(Payload, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        handler.RequestCount.ShouldBe(1);
        handler.LastRequest!.Method.ShouldBe(HttpMethod.Post);
        handler.LastRequest.RequestUri!.AbsoluteUri.ShouldBe("https://o42.ingest.de.sentry.io/api/4242/envelope/");
        handler.LastRequest.Headers.GetValues("X-Sentry-Auth").ShouldHaveSingleItem()
            .ShouldBe("Sentry sentry_version=7, sentry_client=lotro-po-polsku/1.0, sentry_key=0123456789abcdef");
        handler.LastRequest.Content!.Headers.ContentType!.MediaType.ShouldBe("application/x-sentry-envelope");
    }

    [Fact]
    public async Task SendAsync_AReportWithPolishLettersAndLineBreaks_SendsBothTextsExactlyAsShown()
    {
        // Arrange
        using HttpResponseMessage response = new(HttpStatusCode.OK);
        using StubHttpMessageHandler handler = new(response);

        // Act
        await Sut(handler).SendAsync(Payload, CancellationToken.None);

        // Assert: the length counts bytes, and a letter such as ż takes two.
        (JsonElement header, List<(JsonElement Header, string Text, char After)> items) = ReadEnvelope(handler.LastRequestBody!);
        header.GetProperty("event_id").GetString().ShouldBe("0f8fad5bd9cb469fa16570867728950e");
        header.GetProperty("sent_at").GetDateTimeOffset().ShouldBe(Now);
        items.Select(item => item.Header.GetProperty("type").GetString()).ShouldBe(["event", "attachment"]);
        items.Select(item => item.Text).ShouldBe([Payload.EventJson, Payload.LogText]);
        items.Select(item => item.After).ShouldBe(['\n', '\n']);
        items.Select(item => item.Header.GetProperty("content_type").GetString()).ShouldBe(["application/json", "text/plain"]);
        items[0].Header.TryGetProperty("filename", out _).ShouldBeFalse();
        items[1].Header.GetProperty("filename").GetString().ShouldBe("LotroPoPolsku.log");
    }

    [Fact]
    public async Task SendAsync_AReportOfAFailedUpdate_NamesTheAttachmentAfterTheInstallersLog()
    {
        // Arrange
        using HttpResponseMessage response = new(HttpStatusCode.OK);
        using StubHttpMessageHandler handler = new(response);

        // Act
        await Sut(handler).SendAsync(Payload with { AttachmentFileName = "update-install.log" }, CancellationToken.None);

        // Assert: Sentry shows which log a report carries (#1723).
        (_, List<(JsonElement Header, string Text, char After)> items) = ReadEnvelope(handler.LastRequestBody!);
        items[1].Header.GetProperty("filename").GetString().ShouldBe("update-install.log");
    }

    [Fact]
    public async Task SendAsync_AReportWithNoLog_HasNoAttachment()
    {
        // Arrange
        using HttpResponseMessage response = new(HttpStatusCode.OK);
        using StubHttpMessageHandler handler = new(response);

        // Act
        await Sut(handler).SendAsync(Payload with { LogText = string.Empty }, CancellationToken.None);

        // Assert
        ReadEnvelope(handler.LastRequestBody!).Items.ShouldHaveSingleItem()
            .Header.GetProperty("type").GetString().ShouldBe("event");
    }

    [Fact]
    public async Task SendAsync_AFailureAndALogFullOfNames_SendsNoneOfThem()
    {
        // Arrange
        const string sentence = @"KOMPUTER-ŁUKASZA: Łukasz has no right to 'C:\Users\Łukasz\Games'.";
        ErrorReportBuilder builder = new(new ErrorReportScrubber(
            new ComputerNames("Łukasz", @"C:\Users\Łukasz", "KOMPUTER-ŁUKASZ", "KOMPUTER-ŁUKASZA")));
        ErrorReportPayload payload = builder.Build(
            new ErrorReportDraft(
                Guid.NewGuid(),
                new ErrorReportFailure("launch", "PatchAndPlay.Unexpected", sentence, ErrorReportException.From(new IOException(sentence))),
                Now,
                IsCrash: false,
                new ErrorReportVersions("0.2.1", "10.0.26300.0", "10.0.1"),
                $"{sentence}\n"),
            sentence).Value;
        using HttpResponseMessage response = new(HttpStatusCode.OK);
        using StubHttpMessageHandler handler = new(response);

        // Act
        await Sut(handler).SendAsync(payload, CancellationToken.None);

        // Assert: the whole request is checked, its headers too.
        string sent = handler.LastRequest + Encoding.UTF8.GetString(handler.LastRequestBody!);
        sent.ShouldContain("has no right to");
        sent.ShouldNotContain("Łukasz", Case.Insensitive);
        sent.ShouldNotContain("KOMPUTER", Case.Insensitive);
        sent.ShouldNotContain(@"C:\Users", Case.Insensitive);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, DomainErrors.ErrorReport.LimitReachedCode)]
    [InlineData(HttpStatusCode.BadRequest, DomainErrors.ErrorReport.RefusedCode)]
    [InlineData(HttpStatusCode.Forbidden, DomainErrors.ErrorReport.RefusedCode)]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, DomainErrors.ErrorReport.RefusedCode)]
    [InlineData(HttpStatusCode.InternalServerError, DomainErrors.ErrorReport.RefusedCode)]
    [InlineData(HttpStatusCode.Found, DomainErrors.ErrorReport.RefusedCode)]
    public async Task SendAsync_AnAnswerOtherThanSuccess_FailsWithItsReason(HttpStatusCode status, string expectedCode)
    {
        // Arrange
        using HttpResponseMessage response = new(status);
        using StubHttpMessageHandler handler = new(response);

        // Act
        Result result = await Sut(handler).SendAsync(Payload, CancellationToken.None);

        // Assert
        result.Error.Code.ShouldBe(expectedCode);
        handler.RequestCount.ShouldBe(1);
    }

    [Fact]
    public async Task SendAsync_NoNetwork_FailsWithANetworkError()
    {
        // Arrange
        using ThrowingHttpMessageHandler handler = new();

        // Act
        Result result = await Sut(handler).SendAsync(Payload, CancellationToken.None);

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.ErrorReport.NetworkErrorCode);
    }

    [Fact]
    public async Task SendAsync_NoAnswerInTime_FailsWithANetworkError()
    {
        // Arrange
        using SilentHttpMessageHandler handler = new();
        using HttpClient client = new(handler, disposeHandler: false) { Timeout = TimeSpan.FromMilliseconds(50) };
        SentryErrorReportSender sut = new(client, Dsn, TimeProvider.System);

        // Act
        Result result = await sut.SendAsync(Payload, CancellationToken.None);

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.ErrorReport.NetworkErrorCode);
    }

    [Fact]
    public async Task AddInfrastructureServices_TheRegisteredSender_UsesTheErrorReportsOwnClientAndTheBuiltInProject()
    {
        // Arrange: that client follows no redirect and keeps no cookie; the shared one does both.
        using HttpResponseMessage response = new(HttpStatusCode.OK);
        using StubHttpMessageHandler handler = new(response);
        ServiceCollection services = new();
        services.AddInfrastructureServices();
        services.AddKeyedSingleton(
            InfrastructureDependencyInjection.ErrorReportHttpClientKey, new HttpClient(handler, disposeHandler: false));
        await using ServiceProvider serviceProvider = services.BuildServiceProvider();

        // Act
        Result result = await serviceProvider.GetRequiredService<IErrorReportSender>().SendAsync(Payload, CancellationToken.None);

        // Assert
        Uri dsn = new(SentryConstants.Dsn);
        result.IsSuccess.ShouldBeTrue();
        handler.LastRequest.ShouldNotBeNull().RequestUri!.AbsoluteUri.ShouldBe($"https://{dsn.Host}/api{dsn.AbsolutePath}/envelope/");
        handler.LastRequest.Headers.GetValues("X-Sentry-Auth").ShouldHaveSingleItem().ShouldEndWith($"sentry_key={dsn.UserInfo}");
    }

    private static SentryErrorReportSender Sut(HttpMessageHandler handler) =>
        new(new HttpClient(handler, disposeHandler: false), Dsn, new FakeTimeProvider(Now));

    /// <summary>Reads the bytes as Sentry does: a JSON line, then as many bytes as that line says.</summary>
    private static (JsonElement Header, List<(JsonElement Header, string Text, char After)> Items) ReadEnvelope(byte[] body)
    {
        int position = 0;
        JsonElement header = ReadLine(body, ref position);
        List<(JsonElement Header, string Text, char After)> items = [];
        while (position < body.Length)
        {
            JsonElement itemHeader = ReadLine(body, ref position);
            int length = itemHeader.GetProperty("length").GetInt32();
            items.Add((itemHeader, Encoding.UTF8.GetString(body, position, length), (char)body[position + length]));
            position += length + 1;
        }

        return (header, items);
    }

    private static JsonElement ReadLine(byte[] body, ref int position)
    {
        int end = Array.IndexOf(body, (byte)'\n', position);
        JsonElement line = JsonDocument.Parse(body.AsMemory(position, end - position)).RootElement;
        position = end + 1;
        return line;
    }

    /// <summary>Takes the request and never answers.</summary>
    private sealed class SilentHttpMessageHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}
