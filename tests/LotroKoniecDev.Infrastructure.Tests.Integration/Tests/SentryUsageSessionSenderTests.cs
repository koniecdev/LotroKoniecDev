using System.Net;
using System.Text;
using System.Text.Json;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.UsageStatistics;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Infrastructure.Network;
using LotroKoniecDev.Infrastructure.Tests.Integration.Shared;
using LotroKoniecDev.Primitives.Constants;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace LotroKoniecDev.Infrastructure.Tests.Integration.Tests;

/// <summary>One session update on the wire, as Sentry's Release Health reads it (spec 0021). No test sends to the real project.</summary>
public sealed class SentryUsageSessionSenderTests
{
    private static readonly Uri Dsn = new("https://0123456789abcdef@o42.ingest.de.sentry.io/4242");

    private static readonly DateTimeOffset Now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    private static readonly UsageSessionUpdate Update = new(
        new Guid("8333339f-5675-4f89-a9a0-1c935255ab58"),
        new Guid("2d6f0d3c-6c1f-4a3e-9e5b-0d3b1f2a7c41"),
        Init: true,
        new DateTimeOffset(2026, 12, 14, 11, 0, 0, TimeSpan.FromHours(1)),
        new DateTimeOffset(2026, 12, 14, 11, 30, 0, TimeSpan.FromHours(1)),
        UsageSessionStatus.Crashed,
        Errors: 1,
        "0.4.0");

    [Fact]
    public async Task SendAsync_AnUpdate_PostsOneEnvelopeToTheProjectsAddress()
    {
        // Arrange
        using HttpResponseMessage response = new(HttpStatusCode.OK);
        using StubHttpMessageHandler handler = new(response);

        // Act
        Result result = await Sut(handler).SendAsync(Update, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        handler.RequestCount.ShouldBe(1);
        handler.LastRequest!.RequestUri!.AbsoluteUri.ShouldBe("https://o42.ingest.de.sentry.io/api/4242/envelope/");
        handler.LastRequest.Headers.GetValues("X-Sentry-Auth").ShouldHaveSingleItem()
            .ShouldBe("Sentry sentry_version=7, sentry_client=lotro-po-polsku/1.0, sentry_key=0123456789abcdef");
        handler.LastRequest.Content!.Headers.ContentType!.MediaType.ShouldBe("application/x-sentry-envelope");
    }

    [Fact]
    public async Task SendAsync_AnUpdate_SendsOneSessionItemWithOnlyTheListedFields()
    {
        // Arrange
        using HttpResponseMessage response = new(HttpStatusCode.OK);
        using StubHttpMessageHandler handler = new(response);

        // Act
        await Sut(handler).SendAsync(Update, CancellationToken.None);

        // Assert: a session is not an event, so the envelope has no event id.
        (JsonElement header, JsonElement itemHeader, JsonElement session) = ReadEnvelope(handler.LastRequestBody!);
        header.EnumerateObject().Select(property => property.Name).ShouldBe(["sent_at"]);
        header.GetProperty("sent_at").GetDateTimeOffset().ShouldBe(Now);
        itemHeader.GetProperty("type").GetString().ShouldBe("session");
        session.EnumerateObject().Select(property => property.Name)
            .ShouldBe(["sid", "did", "init", "started", "timestamp", "status", "errors", "attrs"]);
        session.GetProperty("sid").GetString().ShouldBe("8333339f-5675-4f89-a9a0-1c935255ab58");
        session.GetProperty("did").GetString().ShouldBe("2d6f0d3c-6c1f-4a3e-9e5b-0d3b1f2a7c41");
        session.GetProperty("init").GetBoolean().ShouldBeTrue();
        session.GetProperty("started").GetString().ShouldBe("2026-12-14T10:00:00.000Z");
        session.GetProperty("timestamp").GetString().ShouldBe("2026-12-14T10:30:00.000Z");
        session.GetProperty("status").GetString().ShouldBe("crashed");
        session.GetProperty("errors").GetInt32().ShouldBe(1);
        session.GetProperty("attrs").EnumerateObject().Select(property => $"{property.Name}={property.Value.GetString()}")
            .ShouldBe(["release=lotro-po-polsku@0.4.0", "environment=production"]);
    }

    [Fact]
    public async Task SendAsync_AnUpdate_FramesItsOneItemByItsLengthInBytes()
    {
        // Arrange
        using HttpResponseMessage response = new(HttpStatusCode.OK);
        using StubHttpMessageHandler handler = new(response);

        // Act
        await Sut(handler).SendAsync(Update, CancellationToken.None);

        // Assert: the envelope's line, the item's line, the item, and the line break after it.
        string[] lines = Encoding.UTF8.GetString(handler.LastRequestBody!).Split('\n');
        lines.Length.ShouldBe(4);
        lines[3].ShouldBeEmpty();
        JsonDocument.Parse(lines[1]).RootElement.GetProperty("length").GetInt32().ShouldBe(Encoding.UTF8.GetByteCount(lines[2]));
    }

    [Theory]
    [InlineData(UsageSessionStatus.Ok, "ok")]
    [InlineData(UsageSessionStatus.Exited, "exited")]
    [InlineData(UsageSessionStatus.Crashed, "crashed")]
    [InlineData(UsageSessionStatus.Abnormal, "abnormal")]
    public async Task SendAsync_EachStatus_UsesSentrysName(UsageSessionStatus status, string expected)
    {
        // Arrange
        using HttpResponseMessage response = new(HttpStatusCode.OK);
        using StubHttpMessageHandler handler = new(response);

        // Act
        await Sut(handler).SendAsync(Update with { Status = status }, CancellationToken.None);

        // Assert
        ReadEnvelope(handler.LastRequestBody!).Session.GetProperty("status").GetString().ShouldBe(expected);
    }

    [Fact]
    public async Task SendAsync_ADeveloperBuild_GoesToTheDevelopmentEnvironment()
    {
        // Arrange
        using HttpResponseMessage response = new(HttpStatusCode.OK);
        using StubHttpMessageHandler handler = new(response);

        // Act
        await Sut(handler).SendAsync(Update with { AppVersion = "0.0.0" }, CancellationToken.None);

        // Assert
        ReadEnvelope(handler.LastRequestBody!).Session.GetProperty("attrs").GetProperty("environment").GetString().ShouldBe("development");
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, DomainErrors.ErrorReport.LimitReachedCode)]
    [InlineData(HttpStatusCode.BadRequest, DomainErrors.ErrorReport.RefusedCode)]
    [InlineData(HttpStatusCode.Found, DomainErrors.ErrorReport.RefusedCode)]
    [InlineData(HttpStatusCode.InternalServerError, DomainErrors.ErrorReport.ServerErrorCode)]
    [InlineData(HttpStatusCode.ServiceUnavailable, DomainErrors.ErrorReport.ServerErrorCode)]
    public async Task SendAsync_AnAnswerOtherThanSuccess_FailsWithItsReason(HttpStatusCode status, string expectedCode)
    {
        // Arrange
        using HttpResponseMessage response = new(status);
        using StubHttpMessageHandler handler = new(response);

        // Act
        Result result = await Sut(handler).SendAsync(Update, CancellationToken.None);

        // Assert
        result.Error.Code.ShouldBe(expectedCode);
    }

    [Fact]
    public async Task SendAsync_NoNetwork_FailsWithANetworkError()
    {
        // Arrange
        using ThrowingHttpMessageHandler handler = new();

        // Act
        Result result = await Sut(handler).SendAsync(Update, CancellationToken.None);

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.ErrorReport.NetworkErrorCode);
    }

    [Fact]
    public async Task AddInfrastructureServices_TheRegisteredSender_UsesTheErrorReportsOwnClientAndTheBuiltInProject()
    {
        // Arrange: that client follows no redirect and keeps no cookie.
        using HttpResponseMessage response = new(HttpStatusCode.OK);
        using StubHttpMessageHandler handler = new(response);
        ServiceCollection services = new();
        services.AddInfrastructureServices();
        services.AddKeyedSingleton(
            InfrastructureDependencyInjection.ErrorReportHttpClientKey, new HttpClient(handler, disposeHandler: false));
        await using ServiceProvider serviceProvider = services.BuildServiceProvider();

        // Act
        Result result = await serviceProvider.GetRequiredService<IUsageSessionSender>().SendAsync(Update, CancellationToken.None);

        // Assert
        Uri dsn = new(SentryConstants.Dsn);
        result.IsSuccess.ShouldBeTrue();
        handler.LastRequest.ShouldNotBeNull().RequestUri!.AbsoluteUri.ShouldBe($"https://{dsn.Host}/api{dsn.AbsolutePath}/envelope/");
    }

    private static SentryUsageSessionSender Sut(HttpMessageHandler handler) =>
        new(new HttpClient(handler, disposeHandler: false), Dsn, new FakeTimeProvider(Now));

    /// <summary>The envelope's line, the item's line and the item; their framing has a test of its own.</summary>
    private static (JsonElement Header, JsonElement ItemHeader, JsonElement Session) ReadEnvelope(byte[] body)
    {
        string[] lines = Encoding.UTF8.GetString(body).Split('\n');
        return (JsonDocument.Parse(lines[0]).RootElement, JsonDocument.Parse(lines[1]).RootElement, JsonDocument.Parse(lines[2]).RootElement);
    }
}
