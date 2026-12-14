using LotroKoniecDev.Application.Features.UsageStatistics;
using LotroKoniecDev.DesktopApp.Presentation.Consent;
using LotroKoniecDev.DesktopApp.Tests.Unit.Shared;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Tests;

/// <summary>The usage statistics follow the player's consent (spec 0021, "Usage statistics").</summary>
public sealed class UsageStatisticsSessionTests
{
    private readonly ViewModelBuilder _builder = new();

    [Fact]
    public void StartAndEnd_WithNoConsent_NeverTouchTheFileOrTheNetwork()
    {
        // Arrange
        _builder.ConsentFile.Contents = ViewModelBuilder.ConsentJson(crashReports: true, usageStatistics: false);
        UsageStatisticsSession sut = _builder.Statistics;

        // Act
        sut.Start();
        sut.EndCleanly();

        // Assert
        _builder.UsageSessions.ReadCount.ShouldBe(0);
        _builder.UsageSessions.WriteCount.ShouldBe(0);
        _builder.SentSessions.ShouldBeEmpty();
    }

    [Fact]
    public void CloseLastRun_WithNoConsent_DeletesAFileAnEarlierRunLeft()
    {
        // Arrange: the consent ended with new texts, or the file outlived a failed delete.
        _builder.UsageSessions.Record = new UsageSessionRecord("0.2.0", Guid.NewGuid(), Current: null, []);

        // Act
        _builder.Statistics.CloseLastRun(crashedAt: null);

        // Assert
        _builder.UsageSessions.Record.ShouldBeNull();
        _builder.UsageSessions.ReadCount.ShouldBe(0);
    }

    [Fact]
    public async Task Start_WithConsent_SendsTheSessionsFirstUpdate()
    {
        // Arrange
        _builder.ConsentFile.Contents = ViewModelBuilder.ConsentJson(crashReports: false, usageStatistics: true);

        // Act
        _builder.Statistics.Start();
        await SentAsync(1);

        // Assert
        UsageSessionUpdate sent = _builder.SentSessions.ShouldHaveSingleItem();
        sent.Init.ShouldBeTrue();
        sent.Status.ShouldBe(UsageSessionStatus.Ok);
        sent.AppVersion.ShouldBe("0.2.0");
    }

    [Fact]
    public async Task Start_ThenTheSwitchTurnedOn_StartsASessionAtOnce()
    {
        // Arrange
        _builder.ConsentFile.Contents = ViewModelBuilder.ConsentJson(crashReports: false, usageStatistics: false);
        _builder.Statistics.Start();

        // Act
        _builder.Consent.SetUsageStatistics(true);
        await SentAsync(1);

        // Assert
        _builder.SentSessions.ShouldHaveSingleItem().Init.ShouldBeTrue();
    }

    [Fact]
    public async Task Start_ThenTheSwitchTurnedOff_DeletesTheFileWithItsId()
    {
        // Arrange: the app runs the send's end and the switch on its one UI thread; here the send must end first.
        _builder.ConsentFile.Contents = ViewModelBuilder.ConsentJson(crashReports: false, usageStatistics: true);
        _builder.Statistics.Start();
        await SentAsync(1);

        // Act
        _builder.Consent.SetUsageStatistics(false);

        // Assert
        _builder.UsageSessions.Record.ShouldBeNull();
        _builder.UsageSessions.DeleteCount.ShouldBe(1);
    }

    [Fact]
    public async Task Start_ThenTheOtherSwitchChanged_LeavesTheStatisticsAlone()
    {
        // Arrange
        _builder.ConsentFile.Contents = ViewModelBuilder.ConsentJson(crashReports: false, usageStatistics: true);
        _builder.Statistics.Start();
        await SentAsync(1);

        // Act
        _builder.Consent.SetCrashReports(true);
        await Task.Delay(TimeSpan.FromMilliseconds(50));

        // Assert
        _builder.SentSessions.ShouldHaveSingleItem();
        _builder.UsageSessions.DeleteCount.ShouldBe(0);
    }

    [Fact]
    public async Task EndCleanly_WithConsent_WritesTheEndAndSendsNothingMore()
    {
        // Arrange
        _builder.ConsentFile.Contents = ViewModelBuilder.ConsentJson(crashReports: false, usageStatistics: true);
        _builder.Statistics.Start();
        await SentAsync(1);

        // Act
        _builder.Statistics.EndCleanly();

        // Assert
        _builder.UsageSessions.Record.ShouldNotBeNull().Current.ShouldNotBeNull().EndedAt.ShouldNotBeNull();
        _builder.SentSessions.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task CloseLastRun_WithConsentAfterACrash_SendsTheCrashAtTheNextStart()
    {
        // Arrange: the last run's session never ended cleanly.
        _builder.ConsentFile.Contents = ViewModelBuilder.ConsentJson(crashReports: false, usageStatistics: true);
        Guid installationId = Guid.NewGuid();
        DateTimeOffset started = DateTimeOffset.UtcNow.AddHours(-1);
        _builder.UsageSessions.Record = new UsageSessionRecord(
            "0.1.1", installationId, new UsageSessionState(Guid.NewGuid(), started, EndedAt: null, IsInitSent: true), []);

        // Act
        _builder.Statistics.CloseLastRun(started.AddMinutes(10));
        _builder.Statistics.Start();
        await SentAsync(2);

        // Assert: the crash is counted under the version that crashed.
        _builder.SentSessions.Select(update => (update.Status, update.AppVersion))
            .ShouldBe([(UsageSessionStatus.Crashed, "0.1.1"), (UsageSessionStatus.Ok, "0.2.0")]);
    }

    /// <summary>The send runs on the thread pool, as in the app, so the test waits for it.</summary>
    private async Task SentAsync(int count)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        while (_builder.SentSessions.Count < count || _builder.UsageSessions.Record is { Pending.Count: > 0 })
        {
            await Task.Delay(TimeSpan.FromMilliseconds(5), timeout.Token);
        }
    }
}
