using System.Net;
using System.Net.Http.Headers;
using System.Text;
using LotroKoniecDev.Frontend.Infrastructure.DesktopReleases;
using LotroKoniecDev.Frontend.Tests.Unit.Shared;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.DesktopReleases;

/// <summary>
/// The download button's lookup (#1650): only on a click, about 10 minutes in memory, the last good address
/// after a failure, and a bounded number of calls to GitHub whatever the traffic (owner decision 2 of
/// 2026-12-15).
/// </summary>
public sealed class DesktopInstallerLocatorTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private static readonly Uri Installer030 = PublishedReleaseBuilder.InstallerUri("desktop-v0.3.0");

    private static readonly Dictionary<string, Func<HttpResponseMessage>> AnswersByName = new(StringComparer.Ordinal)
    {
        ["404"] = () => new HttpResponseMessage(HttpStatusCode.NotFound),
        ["redirect"] = () => new HttpResponseMessage(HttpStatusCode.Found)
        {
            Headers = { Location = new Uri("https://evil.example/releases") }
        },
        ["not JSON"] = () => GitHubStandIn.Json("<html>Unicorn!</html>"),
        ["an object instead of a list"] = () => GitHubStandIn.Json("""{"message":"Not Found"}"""),
        ["no signed desktop release"] = () => GitHubStandIn.Json("""[{"tag_name":"v0.15.0","draft":false,"prerelease":false,"assets":[]}]"""),
        ["a list too large"] = () =>
        {
            HttpResponseMessage response = GitHubStandIn.Json("[]");
            response.Content.Headers.ContentLength = DesktopReleaseRule.MaxReleaseListBytes + 1;
            return response;
        },
        ["a list too large with no length"] = () => GitHubStandIn.Unsized(DesktopReleaseRule.MaxReleaseListBytes + 1)
    };

    private readonly FakeTimeProvider _time = new(Start);
    private readonly GitHubStandIn _gitHub = new();
    private readonly CancellationTokenSource _hostStopped = new();
    private readonly CapturingLoggerProvider _logs = new();
    private readonly LoggerFactory _loggerFactory;
    private readonly DesktopInstallerLocator _sut;

    public static TheoryData<string> AnswersWeCannotUse => new(AnswersByName.Keys);

    [Fact]
    public async Task FindInstallerAsync_FirstClick_AsksGitHubsReleaseListForTheNewestSignedInstaller()
    {
        // Arrange
        _gitHub.Answer = () => GitHubStandIn.ReleaseList("desktop-v0.3.0");

        // Act
        Uri? installer = await _sut.FindInstallerAsync(CancellationToken.None);

        // Assert
        installer.ShouldBe(Installer030);
        HttpRequestMessage request = _gitHub.LastRequest.ShouldNotBeNull();
        request.Method.ShouldBe(HttpMethod.Get);
        request.RequestUri.ShouldBe(DesktopReleaseRule.ReleasesListUri);
        request.Headers.Accept.ShouldHaveSingleItem().MediaType.ShouldBe("application/vnd.github+json");
    }

    [Fact]
    public async Task FindInstallerAsync_AgainWithinTenMinutes_ServesTheSameAddressWithoutAskingGitHub()
    {
        // Arrange
        _gitHub.Answer = () => GitHubStandIn.ReleaseList("desktop-v0.3.0");
        await _sut.FindInstallerAsync(CancellationToken.None);
        _time.Advance(DesktopInstallerLocator.FreshFor - TimeSpan.FromSeconds(1));

        // Act
        Uri? installer = await _sut.FindInstallerAsync(CancellationToken.None);

        // Assert
        installer.ShouldBe(Installer030);
        _gitHub.Calls.ShouldBe(1);
    }

    [Fact]
    public async Task FindInstallerAsync_AfterTenMinutes_LooksUpAgainAndServesTheNewRelease()
    {
        // Arrange
        _gitHub.Answer = () => GitHubStandIn.ReleaseList("desktop-v0.3.0");
        await _sut.FindInstallerAsync(CancellationToken.None);
        _gitHub.Answer = () => GitHubStandIn.ReleaseList("desktop-v0.4.0", "desktop-v0.3.0");
        _time.Advance(DesktopInstallerLocator.FreshFor);

        // Act
        Uri? installer = await _sut.FindInstallerAsync(CancellationToken.None);

        // Assert
        installer.ShouldBe(PublishedReleaseBuilder.InstallerUri("desktop-v0.4.0"));
        _gitHub.Calls.ShouldBe(2);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task FindInstallerAsync_GitHubFailsAfterAGoodLookup_ServesTheLastGoodAddressAndLogsInformation(
        HttpStatusCode status)
    {
        // Arrange
        await FindAGoodAddressFirstAsync();
        _gitHub.Answer = () => new HttpResponseMessage(status);

        // Act
        Uri? installer = await _sut.FindInstallerAsync(CancellationToken.None);

        // Assert
        installer.ShouldBe(Installer030);
        CapturingLoggerProvider.LogEntry entry = _logs.Entries.ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Information);
        entry.Message.ShouldContain(((int)status).ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task FindInstallerAsync_TheNetworkFailsAfterAGoodLookup_ServesTheLastGoodAddressAndLogsInformation()
    {
        // Arrange
        await FindAGoodAddressFirstAsync();
        _gitHub.Answer = () => throw new HttpRequestException("Connection refused.");

        // Act
        Uri? installer = await _sut.FindInstallerAsync(CancellationToken.None);

        // Assert
        installer.ShouldBe(Installer030);
        _logs.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Information);
    }

    [Fact]
    public async Task FindInstallerAsync_TheNetworkFailsWithNoGoodAddressYet_OffersNothingAndLogsAWarning()
    {
        // Arrange
        _gitHub.Answer = () => throw new HttpRequestException("Connection refused.");

        // Act
        Uri? installer = await _sut.FindInstallerAsync(CancellationToken.None);

        // Assert
        installer.ShouldBeNull();
        _logs.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Warning);
    }

    [Fact]
    public async Task FindInstallerAsync_TheConnectionBreaksInTheBodyWithNoGoodAddressYet_OffersNothingAndLogsAWarning()
    {
        // Arrange: a broken body is an outage, not a list too large.
        _gitHub.Answer = GitHubStandIn.BrokenBody;

        // Act
        Uri? installer = await _sut.FindInstallerAsync(CancellationToken.None);

        // Assert
        installer.ShouldBeNull();
        CapturingLoggerProvider.LogEntry entry = _logs.Entries.ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Warning);
        entry.Message.ShouldNotContain("too large");
    }

    [Fact]
    public async Task FindInstallerAsync_TheConnectionBreaksInTheBodyAfterAGoodLookup_ServesTheLastGoodAddressAndLogsInformation()
    {
        // Arrange
        await FindAGoodAddressFirstAsync();
        _gitHub.Answer = GitHubStandIn.BrokenBody;

        // Act
        Uri? installer = await _sut.FindInstallerAsync(CancellationToken.None);

        // Assert
        installer.ShouldBe(Installer030);
        _logs.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Information);
    }

    [Fact]
    public async Task FindInstallerAsync_AfterAFailedLookup_WaitsAMinuteBeforeAskingGitHubAgain()
    {
        // Arrange
        _gitHub.Answer = () => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        await _sut.FindInstallerAsync(CancellationToken.None);
        _time.Advance(DesktopInstallerLocator.WaitAfterFailure - TimeSpan.FromSeconds(1));
        Uri? duringTheWait = await _sut.FindInstallerAsync(CancellationToken.None);
        _gitHub.Answer = () => GitHubStandIn.ReleaseList("desktop-v0.3.0");
        _time.Advance(TimeSpan.FromSeconds(1));

        // Act
        Uri? afterTheWait = await _sut.FindInstallerAsync(CancellationToken.None);

        // Assert
        duringTheWait.ShouldBeNull();
        afterTheWait.ShouldBe(Installer030);
        _gitHub.Calls.ShouldBe(2);
    }

    [Theory]
    [MemberData(nameof(AnswersWeCannotUse))]
    public async Task FindInstallerAsync_AnAnswerWeCannotUse_OffersNothingAndLogsAWarning(string answerName)
    {
        // Arrange
        _gitHub.Answer = AnswersByName[answerName];

        // Act
        Uri? installer = await _sut.FindInstallerAsync(CancellationToken.None);

        // Assert
        installer.ShouldBeNull();
        _logs.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Warning);
    }

    [Theory]
    [MemberData(nameof(AnswersWeCannotUse))]
    public async Task FindInstallerAsync_AnAnswerWeCannotUseAfterAGoodLookup_ServesTheLastGoodAddressButStillWarns(
        string answerName)
    {
        // Arrange
        await FindAGoodAddressFirstAsync();
        _gitHub.Answer = AnswersByName[answerName];

        // Act
        Uri? installer = await _sut.FindInstallerAsync(CancellationToken.None);

        // Assert
        installer.ShouldBe(Installer030);
        _logs.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Warning);
    }

    [Theory]
    [InlineData("utf8")]
    [InlineData("bogus")]
    [InlineData("utf-7")]
    [InlineData("\"utf-8\"")]
    [InlineData("iso-8859-2")]
    public async Task FindInstallerAsync_AnAnswerThatNamesAnyCharset_ReadsItAsUtf8(string charset)
    {
        // Arrange: JSON is UTF-8 whatever the header says, and a name .NET does not know must not end the request
        // in a 500.
        _gitHub.Answer = () =>
        {
            HttpResponseMessage response = GitHubStandIn.ReleaseList("desktop-v0.3.0");
            response.Content.Headers.ContentType = MediaTypeHeaderValue.Parse($"application/json; charset={charset}");
            return response;
        };

        // Act
        Uri? installer = await _sut.FindInstallerAsync(CancellationToken.None);

        // Assert
        installer.ShouldBe(Installer030);
        _logs.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task FindInstallerAsync_AnAnswerWithAByteOrderMark_ReadsIt()
    {
        // Arrange
        byte[] json = Encoding.UTF8.GetBytes(GitHubStandIn.ReleaseListJson("desktop-v0.3.0"));
        _gitHub.Answer = () => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([.. Encoding.UTF8.Preamble, .. json])
        };

        // Act
        Uri? installer = await _sut.FindInstallerAsync(CancellationToken.None);

        // Assert
        installer.ShouldBe(Installer030);
    }

    [Fact]
    public async Task FindInstallerAsync_GitHubsRateLimit_WaitsAsLongAsGitHubAsks()
    {
        // Arrange
        await FindAGoodAddressFirstAsync();
        _gitHub.Answer = () => RateLimited(HttpStatusCode.Forbidden, retryAfterSeconds: 300);
        await _sut.FindInstallerAsync(CancellationToken.None);
        _time.Advance(TimeSpan.FromSeconds(299));
        await _sut.FindInstallerAsync(CancellationToken.None);
        int callsDuringTheWait = _gitHub.Calls;
        _time.Advance(TimeSpan.FromSeconds(1));

        // Act
        await _sut.FindInstallerAsync(CancellationToken.None);

        // Assert
        callsDuringTheWait.ShouldBe(2);
        _gitHub.Calls.ShouldBe(3);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task FindInstallerAsync_GitHubsRateLimitAfterAGoodLookup_ServesTheLastGoodAddressAndWarns(HttpStatusCode status)
    {
        // Arrange: about six lookups an hour never reach the limit, so a limit should never happen (#977).
        await FindAGoodAddressFirstAsync();
        _gitHub.Answer = () => RateLimited(status, retryAfterSeconds: 60);

        // Act
        Uri? installer = await _sut.FindInstallerAsync(CancellationToken.None);

        // Assert
        installer.ShouldBe(Installer030);
        _logs.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Warning);
    }

    [Fact]
    public async Task FindInstallerAsync_GitHubDoesNotAnswerInTime_OffersNothingAndWaitsAMinute()
    {
        // Arrange
        _gitHub.Hold = new TaskCompletionSource();
        Task<Uri?> lookup = _sut.FindInstallerAsync(CancellationToken.None);
        await _gitHub.Entered.Task;

        // Act
        _time.Advance(DesktopInstallerLocator.LookupTimeLimit);
        Uri? installer = await lookup.WaitAsync(TimeSpan.FromSeconds(30));

        // Assert
        installer.ShouldBeNull();
        _logs.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Warning);
        _gitHub.Hold = null;
        await _sut.FindInstallerAsync(CancellationToken.None);
        _gitHub.Calls.ShouldBe(1);
    }

    [Fact]
    public async Task FindInstallerAsync_GitHubDoesNotAnswerInTimeAfterAGoodLookup_ServesTheLastGoodAddressAndLogsInformation()
    {
        // Arrange
        await FindAGoodAddressFirstAsync();
        _gitHub.Entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _gitHub.Hold = new TaskCompletionSource();
        Task<Uri?> lookup = _sut.FindInstallerAsync(CancellationToken.None);
        await _gitHub.Entered.Task;

        // Act
        _time.Advance(DesktopInstallerLocator.LookupTimeLimit);
        Uri? installer = await lookup.WaitAsync(TimeSpan.FromSeconds(30));

        // Assert
        installer.ShouldBe(Installer030);
        _logs.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Information);
    }

    [Fact]
    public async Task FindInstallerAsync_GitHubStopsHalfwayThroughTheBody_GivesUpAtTheTimeLimit()
    {
        // Arrange: the time limit covers the body too, or one stalled answer would hold the lookup for ever.
        _gitHub.Answer = _gitHub.StalledBody;
        Task<Uri?> lookup = _sut.FindInstallerAsync(CancellationToken.None);
        await _gitHub.BodyStarted.Task;

        // Act
        _time.Advance(DesktopInstallerLocator.LookupTimeLimit);
        Uri? installer = await lookup.WaitAsync(TimeSpan.FromSeconds(30));

        // Assert
        installer.ShouldBeNull();
        _logs.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Warning);
    }

    [Fact]
    public async Task FindInstallerAsync_TheHostStopsDuringALookup_LogsNoFailure()
    {
        // Arrange
        _gitHub.Hold = new TaskCompletionSource();
        Task<Uri?> lookup = _sut.FindInstallerAsync(CancellationToken.None);
        await _gitHub.Entered.Task;

        // Act
        await _hostStopped.CancelAsync();
        Uri? installer = await lookup.WaitAsync(TimeSpan.FromSeconds(30));

        // Assert
        installer.ShouldBeNull();
        _logs.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task FindInstallerAsync_ManyVisitorsAtOnceWithNoAddressYet_AskGitHubOnce()
    {
        // Arrange
        _gitHub.Hold = new TaskCompletionSource();
        _gitHub.Answer = () => GitHubStandIn.ReleaseList("desktop-v0.3.0");
        Task<Uri?>[] visitors = Enumerable.Range(0, 5)
            .Select(_ => _sut.FindInstallerAsync(CancellationToken.None))
            .ToArray();
        await _gitHub.Entered.Task;

        // Act
        _gitHub.Hold.SetResult();
        Uri?[] installers = await Task.WhenAll(visitors).WaitAsync(TimeSpan.FromSeconds(30));

        // Assert
        installers.ShouldAllBe(installer => installer == Installer030);
        _gitHub.Calls.ShouldBe(1);
    }

    [Fact]
    public async Task FindInstallerAsync_AnotherVisitorIsLookingAndAnAddressIsKnown_ServesItAtOnce()
    {
        // Arrange
        await FindAGoodAddressFirstAsync();
        _time.Advance(DesktopInstallerLocator.FreshFor);
        _gitHub.Entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _gitHub.Hold = new TaskCompletionSource();
        _gitHub.Answer = () => GitHubStandIn.ReleaseList("desktop-v0.4.0");
        Task<Uri?> firstVisitor = _sut.FindInstallerAsync(CancellationToken.None);
        await _gitHub.Entered.Task;

        // Act
        Uri? secondVisitor = await _sut.FindInstallerAsync(CancellationToken.None);

        // Assert
        secondVisitor.ShouldBe(Installer030);
        firstVisitor.IsCompleted.ShouldBeFalse();
        _gitHub.Hold.SetResult();
        (await firstVisitor.WaitAsync(TimeSpan.FromSeconds(30))).ShouldBe(PublishedReleaseBuilder.InstallerUri("desktop-v0.4.0"));
    }

    [Fact]
    public async Task FindInstallerAsync_TheVisitorWhoStartedTheLookupLeaves_TheLookupFinishesForTheNext()
    {
        // Arrange: a lookup cut short by one visitor would make the next visitor start another one.
        using CancellationTokenSource firstVisitorLeaves = new();
        _gitHub.Hold = new TaskCompletionSource();
        _gitHub.Answer = () => GitHubStandIn.ReleaseList("desktop-v0.3.0");
        Task<Uri?> firstVisitor = _sut.FindInstallerAsync(firstVisitorLeaves.Token);
        await _gitHub.Entered.Task;

        // Act
        await firstVisitorLeaves.CancelAsync();
        _gitHub.Hold.SetResult();
        await firstVisitor.WaitAsync(TimeSpan.FromSeconds(30));
        Uri? nextVisitor = await _sut.FindInstallerAsync(CancellationToken.None);

        // Assert
        _gitHub.LastToken.IsCancellationRequested.ShouldBeFalse();
        nextVisitor.ShouldBe(Installer030);
        _gitHub.Calls.ShouldBe(1);
    }

    [Fact]
    public async Task FindInstallerAsync_AVisitorWhoLeavesWhileWaitingForTheLookup_StopsWaiting()
    {
        // Arrange
        using CancellationTokenSource secondVisitorLeaves = new();
        _gitHub.Hold = new TaskCompletionSource();
        Task<Uri?> firstVisitor = _sut.FindInstallerAsync(CancellationToken.None);
        await _gitHub.Entered.Task;
        Task<Uri?> secondVisitor = _sut.FindInstallerAsync(secondVisitorLeaves.Token);

        // Act
        await secondVisitorLeaves.CancelAsync();

        // Assert
        await Should.ThrowAsync<OperationCanceledException>(secondVisitor);
        _gitHub.Hold.SetResult();
        await firstVisitor.WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Theory]
    [InlineData(null, null, null, 1)]
    [InlineData("120", null, null, 2)]
    [InlineData("5", null, null, 1)]
    [InlineData("7200", null, null, 60)]
    [InlineData("Tue, 15 Dec 2026 12:10:00 GMT", null, null, 10)]
    [InlineData("Tue, 15 Dec 2026 11:00:00 GMT", null, null, 1)]
    [InlineData(null, "0", "+30", 30)]
    [InlineData(null, "0", "+600", 60)]
    [InlineData(null, "0", "-60", 1)]
    [InlineData(null, "5", "+30", 1)]
    [InlineData(null, null, "+30", 1)]
    [InlineData(null, "0", "abc", 1)]
    [InlineData(null, "0", "-5", 1)]
    [InlineData(null, "0", "-99999999999999999", 1)]
    [InlineData(null, "0", "99999999999999999", 1)]
    [InlineData("120", "0", "+30", 2)]
    public void RateLimitWait_GitHubsHeaders_FollowGitHubsOrderWithinAMinuteAndAnHour(
        string? retryAfter, string? remaining, string? reset, int expectedMinutes)
    {
        // Arrange: a reset written "+N" means N minutes after now, as an epoch second.
        using HttpResponseMessage response = new(HttpStatusCode.Forbidden);
        if (retryAfter is not null)
        {
            response.Headers.TryAddWithoutValidation("Retry-After", retryAfter).ShouldBeTrue();
        }

        if (remaining is not null)
        {
            response.Headers.TryAddWithoutValidation("x-ratelimit-remaining", remaining).ShouldBeTrue();
        }

        if (reset is not null)
        {
            string resetValue = reset.StartsWith('+')
                ? Start.AddMinutes(int.Parse(reset[1..], System.Globalization.CultureInfo.InvariantCulture))
                    .ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)
                : reset;
            response.Headers.TryAddWithoutValidation("x-ratelimit-reset", resetValue).ShouldBeTrue();
        }

        // Act
        TimeSpan wait = DesktopInstallerLocator.RateLimitWait(response.Headers, Start);

        // Assert
        wait.ShouldBe(TimeSpan.FromMinutes(expectedMinutes));
    }

    public void Dispose()
    {
        _loggerFactory.Dispose();
        _logs.Dispose();
        _hostStopped.Dispose();
        _gitHub.Dispose();
    }

    public DesktopInstallerLocatorTests()
    {
        IHttpClientFactory httpClientFactory = Substitute.For<IHttpClientFactory>();
        httpClientFactory.CreateClient(DesktopInstallerLocator.HttpClientName).Returns(_ => _gitHub.CreateClient());
        IHostApplicationLifetime lifetime = Substitute.For<IHostApplicationLifetime>();
        lifetime.ApplicationStopped.Returns(_hostStopped.Token);
        _loggerFactory = new LoggerFactory([_logs]);

        _sut = new DesktopInstallerLocator(
            httpClientFactory,
            _time,
            lifetime,
            _loggerFactory.CreateLogger<DesktopInstallerLocator>());
    }

    private async Task FindAGoodAddressFirstAsync()
    {
        _gitHub.Answer = () => GitHubStandIn.ReleaseList("desktop-v0.3.0");
        await _sut.FindInstallerAsync(CancellationToken.None);
        _time.Advance(DesktopInstallerLocator.FreshFor);
    }

    private static HttpResponseMessage RateLimited(HttpStatusCode status, int retryAfterSeconds)
    {
        HttpResponseMessage response = new(status)
        {
            Content = new StringContent("""{"message":"API rate limit exceeded"}""", Encoding.UTF8, "application/json")
        };
        response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(retryAfterSeconds));
        return response;
    }
}
