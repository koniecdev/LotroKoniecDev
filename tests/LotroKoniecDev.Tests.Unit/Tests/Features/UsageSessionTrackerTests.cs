using LotroKoniecDev.Application.Abstractions.Messaging;
using LotroKoniecDev.Application.Features.UsageStatistics;
using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Tests.Shared;
using LotroKoniecDev.Tests.Unit.Shared;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace LotroKoniecDev.Tests.Unit.Tests.Features;

/// <summary>The sessions of the usage statistics (spec 0021, "Usage statistics").</summary>
public sealed class UsageSessionTrackerTests : IDisposable
{
    private const string Version = "0.4.0";

    private static readonly DateTimeOffset Start = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);

    private readonly InMemoryUsageSessionStore _store = new();
    private readonly ICommandHandler<SendUsageSessionCommand, Result> _sendHandler = Substitute.For<ICommandHandler<SendUsageSessionCommand, Result>>();
    private readonly FakeTimeProvider _time = new(Start);
    private readonly CapturingLoggerFactory _loggerFactory = new();
    private readonly UsageSessionTracker _sut;

    public void Dispose() => _loggerFactory.Dispose();

    [Fact]
    public void Begin_NoFile_QueuesOneFirstUpdateWithANewInstallationId()
    {
        // Act
        _sut.Begin(Version);

        // Assert
        UsageSessionRecord record = _store.Record.ShouldNotBeNull();
        record.InstallationId.ShouldNotBe(Guid.Empty);
        record.AppVersion.ShouldBe(Version);
        UsageSessionState session = record.Current.ShouldNotBeNull();
        record.Pending.ShouldHaveSingleItem().ShouldBe(new UsageSessionUpdate(
            session.SessionId, record.InstallationId, Init: true, Start, Start, UsageSessionStatus.Ok, Errors: 0, Version));
    }

    [Fact]
    public void Begin_TheSameVersionAsTheFile_KeepsItsInstallationId()
    {
        // Arrange
        Guid installationId = Guid.NewGuid();
        _store.Record = new UsageSessionRecord(Version, installationId, Current: null, []);

        // Act
        _sut.Begin(Version);

        // Assert
        _store.Record.ShouldNotBeNull().InstallationId.ShouldBe(installationId);
    }

    [Fact]
    public void Begin_ANewVersion_MakesANewInstallationIdAndKeepsTheOldVersionsUpdates()
    {
        // Arrange: one id per version, so a player is never linked across versions (owner decision 2 on #1675).
        Guid oldId = Guid.NewGuid();
        UsageSessionUpdate oldUpdate = new(Guid.NewGuid(), oldId, Init: false, Start, Start, UsageSessionStatus.Abnormal, 0, "0.3.0");
        _store.Record = new UsageSessionRecord("0.3.0", oldId, Current: null, [oldUpdate]);

        // Act
        _sut.Begin(Version);

        // Assert
        UsageSessionRecord record = _store.Record.ShouldNotBeNull();
        record.InstallationId.ShouldNotBe(oldId);
        record.Pending.Count.ShouldBe(2);
        record.Pending[0].ShouldBe(oldUpdate);
        record.Pending[1].InstallationId.ShouldBe(record.InstallationId);
    }

    [Fact]
    public void Begin_Twice_StartsOneSession()
    {
        // Act
        _sut.Begin(Version);
        _sut.Begin(Version);

        // Assert
        _store.Record.ShouldNotBeNull().Pending.ShouldHaveSingleItem();
    }

    [Fact]
    public void Begin_AnUnreadableFile_StartsAFreshOneAndLogsAWarning()
    {
        // Arrange
        _store.IsUnreadable = true;

        // Act
        _sut.Begin(Version);

        // Assert
        _store.Record.ShouldNotBeNull().Pending.ShouldHaveSingleItem().Init.ShouldBeTrue();
        _loggerFactory.Entries.ShouldContain(entry => entry.Level == LogLevel.Warning);
    }

    [Fact]
    public void Begin_AFullQueue_DropsTheOldestUpdates()
    {
        // Arrange
        Guid installationId = Guid.NewGuid();
        List<UsageSessionUpdate> pending = Enumerable.Range(0, UsageSessionTracker.MaxPendingUpdates)
            .Select(_ => new UsageSessionUpdate(Guid.NewGuid(), installationId, false, Start, Start, UsageSessionStatus.Abnormal, 0, Version))
            .ToList();
        _store.Record = new UsageSessionRecord(Version, installationId, Current: null, pending);

        // Act
        _sut.Begin(Version);

        // Assert
        IReadOnlyList<UsageSessionUpdate> kept = _store.Record.ShouldNotBeNull().Pending;
        kept.Count.ShouldBe(UsageSessionTracker.MaxPendingUpdates);
        kept.ShouldNotContain(pending[0]);
        kept[^1].Init.ShouldBeTrue();
    }

    [Fact]
    public void CloseLastRun_ARunThatCrashedBeforeItsFirstUpdateWent_ReplacesItWithACrashThatCountsTheSession()
    {
        // Arrange
        UsageSessionState session = StartedSession(out Guid installationId);
        DateTimeOffset crashedAt = Start.AddMinutes(5);

        // Act
        _sut.CloseLastRun(crashedAt);

        // Assert
        UsageSessionRecord record = _store.Record.ShouldNotBeNull();
        record.Current.ShouldBeNull();
        record.Pending.ShouldHaveSingleItem().ShouldBe(new UsageSessionUpdate(
            session.SessionId, installationId, Init: true, Start, crashedAt, UsageSessionStatus.Crashed, Errors: 1, Version));
    }

    [Fact]
    public void CloseLastRun_ARunThatCrashedAfterItsFirstUpdateWent_SendsACrashThatDoesNotCountItAgain()
    {
        // Arrange
        StartedSession(out _, isInitSent: true);

        // Act
        _sut.CloseLastRun(Start.AddMinutes(5));

        // Assert
        UsageSessionUpdate closing = _store.Record.ShouldNotBeNull().Pending.ShouldHaveSingleItem();
        closing.Status.ShouldBe(UsageSessionStatus.Crashed);
        closing.Init.ShouldBeFalse();
    }

    [Fact]
    public void CloseLastRun_ACrashFromBeforeTheSessionStarted_EndsTheSessionAtItsStart()
    {
        // Arrange: a marker names no session, and our own check refuses an end before the start (spec 0021, "Known gaps").
        StartedSession(out _);

        // Act
        _sut.CloseLastRun(Start.AddMinutes(-5));

        // Assert
        _store.Record.ShouldNotBeNull().Pending.ShouldHaveSingleItem().Timestamp.ShouldBe(Start);
    }

    [Fact]
    public void CloseLastRun_ARunThatWasKilled_IsAbnormal()
    {
        // Arrange
        StartedSession(out _, isInitSent: true);

        // Act
        _sut.CloseLastRun(crashedAt: null);

        // Assert
        UsageSessionUpdate closing = _store.Record.ShouldNotBeNull().Pending.ShouldHaveSingleItem();
        closing.Status.ShouldBe(UsageSessionStatus.Abnormal);
        closing.Errors.ShouldBe(0);
        closing.Timestamp.ShouldBe(Start);
    }

    [Fact]
    public void CloseLastRun_ACleanEndWhoseFirstUpdateWent_QueuesNothing()
    {
        // Arrange: Sentry gets no number from an end with no error.
        StartedSession(out _, isInitSent: true, endedAt: Start.AddHours(1));

        // Act
        _sut.CloseLastRun(crashedAt: null);

        // Assert
        UsageSessionRecord record = _store.Record.ShouldNotBeNull();
        record.Current.ShouldBeNull();
        record.Pending.ShouldBeEmpty();
    }

    [Fact]
    public void CloseLastRun_ACleanEndWhoseFirstUpdateNeverWent_QueuesOneExitThatCountsTheSession()
    {
        // Arrange
        StartedSession(out _, endedAt: Start.AddHours(1));

        // Act
        _sut.CloseLastRun(crashedAt: null);

        // Assert
        UsageSessionUpdate closing = _store.Record.ShouldNotBeNull().Pending.ShouldHaveSingleItem();
        closing.Status.ShouldBe(UsageSessionStatus.Exited);
        closing.Init.ShouldBeTrue();
        closing.Timestamp.ShouldBe(Start.AddHours(1));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CloseLastRun_ACleanEndAndACrashMarkerOfALaterRun_IsNotCountedAsACrash(bool isInitSent)
    {
        // Arrange: run A ended cleanly, run B crashed before its hand-over, and this start takes B's marker.
        StartedSession(out _, isInitSent, endedAt: Start.AddHours(1));

        // Act
        _sut.CloseLastRun(Start.AddHours(2));

        // Assert
        _store.Record.ShouldNotBeNull().Pending.ShouldNotContain(update => update.Status == UsageSessionStatus.Crashed);
    }

    [Fact]
    public void CloseLastRun_ACleanEndStampedBeforeTheStart_EndsAtTheStart()
    {
        // Arrange: the clock was set back during the run, and our own check refuses an end before the start.
        StartedSession(out _, endedAt: Start.AddMinutes(-30));

        // Act
        _sut.CloseLastRun(crashedAt: null);

        // Assert
        _store.Record.ShouldNotBeNull().Pending.ShouldHaveSingleItem().Timestamp.ShouldBe(Start);
    }

    [Fact]
    public void Begin_OverASessionNoStartClosed_ClosesItAsAbnormalFirst()
    {
        // Arrange: CloseLastRun threw at this start, and AppStart only logged it.
        UsageSessionState open = StartedSession(out _, isInitSent: true);

        // Act
        _sut.Begin(Version);

        // Assert
        IReadOnlyList<UsageSessionUpdate> pending = _store.Record.ShouldNotBeNull().Pending;
        pending.Select(update => update.Status).ShouldBe([UsageSessionStatus.Abnormal, UsageSessionStatus.Ok]);
        pending[0].SessionId.ShouldBe(open.SessionId);
    }

    [Fact]
    public void CloseLastRun_NoFile_WritesNothing()
    {
        // Act
        _sut.CloseLastRun(Start);

        // Assert
        _store.WriteCount.ShouldBe(0);
    }

    [Fact]
    public void EndCleanly_DuringASession_WritesOnlyTheEndTime()
    {
        // Arrange
        _sut.Begin(Version);
        _time.Advance(TimeSpan.FromHours(2));

        // Act
        _sut.EndCleanly();

        // Assert
        _store.Record.ShouldNotBeNull().Current.ShouldNotBeNull().EndedAt.ShouldBe(Start.AddHours(2));
        _sendHandler.ReceivedCalls().ShouldBeEmpty();
    }

    [Fact]
    public void EndCleanly_WithNoSessionThisRun_WritesNothing()
    {
        // Arrange: the file holds an earlier run's session, which only the next start closes.
        StartedSession(out _);

        // Act
        _sut.EndCleanly();

        // Assert
        _store.WriteCount.ShouldBe(0);
    }

    [Fact]
    public async Task Forget_ADeleteThatFails_SendsNothingMoreAndLogsAWarning()
    {
        // Arrange: another program, such as an antivirus, holds the file.
        AnswerEverySend(Result.Success());
        _sut.Begin(Version);
        Guid firstId = _store.Record.ShouldNotBeNull().InstallationId;
        _store.DeleteFails = true;

        // Act
        _sut.Forget();
        await _sut.SendPendingAsync(() => true, CancellationToken.None);
        int sentAfterForget = _sendHandler.ReceivedCalls().Count();
        _sut.Begin(Version);

        // Assert: the next start deletes it again, and a session started later gets a new id.
        sentAfterForget.ShouldBe(0);
        _loggerFactory.Entries.ShouldContain(entry => entry.Level == LogLevel.Warning);
        _store.Record.ShouldNotBeNull().InstallationId.ShouldNotBe(firstId);
    }

    [Fact]
    public void Forget_DeletesTheFileAndTheNextSessionStartsFresh()
    {
        // Arrange
        _sut.Begin(Version);
        Guid firstId = _store.Record.ShouldNotBeNull().InstallationId;

        // Act
        _sut.Forget();
        bool goneAfterForget = _store.Record is null;
        _sut.Begin(Version);

        // Assert
        goneAfterForget.ShouldBeTrue();
        _store.Record.ShouldNotBeNull().InstallationId.ShouldNotBe(firstId);
    }

    [Fact]
    public async Task SendPendingAsync_EveryUpdateAnswered_EmptiesTheQueueAndMarksTheFirstUpdateSent()
    {
        // Arrange
        AnswerEverySend(Result.Success());
        _sut.Begin(Version);

        // Act
        await _sut.SendPendingAsync(() => true, CancellationToken.None);

        // Assert
        UsageSessionRecord record = _store.Record.ShouldNotBeNull();
        record.Pending.ShouldBeEmpty();
        record.Current.ShouldNotBeNull().IsInitSent.ShouldBeTrue();
    }

    [Fact]
    public async Task SendPendingAsync_SeveralUpdates_SendsThemOldestFirst()
    {
        // Arrange
        List<UsageSessionStatus> sent = [];
        _sendHandler.Handle(Arg.Do<SendUsageSessionCommand>(command => sent.Add(command.Update.Status)), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        StartedSession(out _, isInitSent: true);
        _sut.CloseLastRun(crashedAt: null);
        _sut.Begin(Version);

        // Act
        await _sut.SendPendingAsync(() => true, CancellationToken.None);

        // Assert
        sent.ShouldBe([UsageSessionStatus.Abnormal, UsageSessionStatus.Ok]);
    }

    public static TheoryData<string, Error> TemporaryFailures() => new()
    {
        { "no network", DomainErrors.ErrorReport.NetworkError("no such host") },
        { "the limit", DomainErrors.ErrorReport.LimitReached },
        { "a 500", DomainErrors.ErrorReport.ServerError(500) },
        { "a 503", DomainErrors.ErrorReport.ServerError(503) }
    };

    [Theory]
    [MemberData(nameof(TemporaryFailures))]
    public async Task SendPendingAsync_ATemporaryFailure_StopsAndKeepsTheQueue(string reason, Error failure)
    {
        // Arrange
        AnswerEverySend(Result.Failure(failure));
        StartedSession(out _, isInitSent: true);
        _sut.CloseLastRun(crashedAt: null);
        _sut.Begin(Version);

        // Act
        await _sut.SendPendingAsync(() => true, CancellationToken.None);

        // Assert
        _store.Record.ShouldNotBeNull().Pending.Count.ShouldBe(2, reason);
        _sendHandler.ReceivedCalls().Count().ShouldBe(1, reason);
    }

    [Fact]
    public async Task SendPendingAsync_ARefusal_DropsThatUpdateBecauseItWouldComeBackTheSame()
    {
        // Arrange
        AnswerEverySend(Result.Failure(DomainErrors.ErrorReport.Refused(400)));
        _sut.Begin(Version);

        // Act
        await _sut.SendPendingAsync(() => true, CancellationToken.None);

        // Assert: a proxy or a firewall can refuse too, so only a taken update counts the session.
        UsageSessionRecord record = _store.Record.ShouldNotBeNull();
        record.Pending.ShouldBeEmpty();
        record.Current.ShouldNotBeNull().IsInitSent.ShouldBeFalse();
    }

    [Fact]
    public async Task CloseLastRun_AfterARefusedFirstUpdate_CountsTheSessionWithTheClosingUpdate()
    {
        // Arrange
        AnswerEverySend(Result.Failure(DomainErrors.ErrorReport.Refused(407)));
        _sut.Begin(Version);
        await _sut.SendPendingAsync(() => true, CancellationToken.None);

        // Act
        _sut.CloseLastRun(crashedAt: null);

        // Assert
        UsageSessionUpdate closing = _store.Record.ShouldNotBeNull().Pending.ShouldHaveSingleItem();
        closing.Status.ShouldBe(UsageSessionStatus.Abnormal);
        closing.Init.ShouldBeTrue();
    }

    [Fact]
    public async Task SendPendingAsync_TheLastRunsUpdateTakenAndThisRunsRefusedForNow_LeavesThisRunUncounted()
    {
        // Arrange: Sentry takes the last run's closing update, which counts that run, then answers 429.
        StartedSession(out _, endedAt: Start.AddHours(1));
        _sut.CloseLastRun(crashedAt: null);
        _sut.Begin(Version);
        int sends = 0;
        _sendHandler.Handle(Arg.Any<SendUsageSessionCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ => ++sends == 1 ? Result.Success() : Result.Failure(DomainErrors.ErrorReport.LimitReached));

        // Act
        await _sut.SendPendingAsync(() => true, CancellationToken.None);

        // Assert: only this run's own first update counts this run.
        UsageSessionRecord record = _store.Record.ShouldNotBeNull();
        record.Current.ShouldNotBeNull().IsInitSent.ShouldBeFalse();
        record.Pending.ShouldHaveSingleItem().SessionId.ShouldBe(record.Current.SessionId);
    }

    [Fact]
    public async Task SendPendingAsync_NotAllowed_SendsNothing()
    {
        // Arrange
        _sut.Begin(Version);

        // Act
        await _sut.SendPendingAsync(() => false, CancellationToken.None);

        // Assert
        _sendHandler.ReceivedCalls().ShouldBeEmpty();
        _store.Record.ShouldNotBeNull().Pending.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task SendPendingAsync_ConsentWithdrawnBetweenTwoSends_StopsBeforeTheSecond()
    {
        // Arrange: the gate reads the live answer before each send.
        bool allowed = true;
        _sendHandler.Handle(Arg.Any<SendUsageSessionCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                allowed = false;
                return new ValueTask<Result>(Result.Success());
            });
        StartedSession(out _, isInitSent: true);
        _sut.CloseLastRun(crashedAt: null);
        _sut.Begin(Version);

        // Act
        await _sut.SendPendingAsync(() => allowed, CancellationToken.None);

        // Assert
        _sendHandler.ReceivedCalls().Count().ShouldBe(1);
    }

    [Fact]
    public async Task SendPendingAsync_TurnedOffDuringASend_WritesNothingAfterIt()
    {
        // Arrange
        TaskCompletionSource<Result> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _sendHandler.Handle(Arg.Any<SendUsageSessionCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ValueTask<Result>(answer.Task));
        _sut.Begin(Version);
        Task sending = _sut.SendPendingAsync(() => true, CancellationToken.None);

        // Act
        _sut.Forget();
        int writesAfterForget = _store.WriteCount;
        answer.SetResult(Result.Success());
        await sending;

        // Assert: the file is gone, and nothing may bring it back.
        _store.Record.ShouldBeNull();
        _store.WriteCount.ShouldBe(writesAfterForget);
    }

    [Fact]
    public async Task SendPendingAsync_TurnedOffAndOnDuringASend_SendsTheNewSessionsFirstUpdate()
    {
        // Arrange
        TaskCompletionSource<Result> firstAnswer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        List<Guid> sent = [];
        _sendHandler.Handle(Arg.Do<SendUsageSessionCommand>(command => sent.Add(command.Update.SessionId)), Arg.Any<CancellationToken>())
            .Returns(_ => sent.Count == 1 ? new ValueTask<Result>(firstAnswer.Task) : new ValueTask<Result>(Result.Success()));
        _sut.Begin(Version);
        Task sending = _sut.SendPendingAsync(() => true, CancellationToken.None);
        await UntilAsync(() => sent.Count > 0);

        // Act
        _sut.Forget();
        _sut.Begin(Version);
        Guid newSession = _store.Record.ShouldNotBeNull().Current.ShouldNotBeNull().SessionId;
        await _sut.SendPendingAsync(() => true, CancellationToken.None);
        firstAnswer.SetResult(Result.Success());
        await sending;

        // Assert: the old update's answer writes nothing into the new file.
        sent.Count.ShouldBe(2);
        sent[1].ShouldBe(newSession);
        UsageSessionRecord record = _store.Record.ShouldNotBeNull();
        record.Pending.ShouldBeEmpty();
        record.Current.ShouldNotBeNull().SessionId.ShouldBe(newSession);
    }

    [Fact]
    public async Task SendPendingAsync_AnUpdateExactlyAtSentrysLimit_IsStillSent()
    {
        // Arrange
        StartedSession(out _, isInitSent: true);
        _sut.CloseLastRun(crashedAt: null);
        AnswerEverySend(Result.Success());
        _time.Advance(UsageSessionTracker.MaxUpdateAge);

        // Act
        await _sut.SendPendingAsync(() => true, CancellationToken.None);

        // Assert
        _sendHandler.ReceivedCalls().Count().ShouldBe(1);
    }

    [Fact]
    public async Task SendPendingAsync_ASecondCallDuringASend_SendsNothingTwice()
    {
        // Arrange
        TaskCompletionSource<Result> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _sendHandler.Handle(Arg.Any<SendUsageSessionCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ValueTask<Result>(answer.Task));
        _sut.Begin(Version);
        Task first = _sut.SendPendingAsync(() => true, CancellationToken.None);
        await UntilAsync(() => _sendHandler.ReceivedCalls().Any());

        // Act: the test answers only after the second call, so a second call that also sends must not be awaited first.
        Task second = _sut.SendPendingAsync(() => true, CancellationToken.None);
        bool returnedAtOnce = second.IsCompleted;
        answer.SetResult(Result.Success());
        await Task.WhenAll(first, second);

        // Assert: the first update went out once, so the run is not counted twice.
        returnedAtOnce.ShouldBeTrue();
        _sendHandler.ReceivedCalls().Count().ShouldBe(1);
    }

    [Fact]
    public void Forget_BeforeAnyReadWithADeleteThatFails_StillGivesTheNextSessionANewId()
    {
        // Arrange: turned off before anything read the file, and another program holds it.
        Guid oldId = Guid.NewGuid();
        _store.Record = new UsageSessionRecord(Version, oldId, Current: null, []);
        _store.DeleteFails = true;

        // Act
        _sut.Forget();
        _sut.Begin(Version);

        // Assert: the file that could not go must not bring the old id back.
        _store.Record.ShouldNotBeNull().InstallationId.ShouldNotBe(oldId);
    }

    [Fact]
    public async Task SendPendingAsync_AnUpdateOlderThanSentryTakes_IsDroppedUnsent()
    {
        // Arrange
        StartedSession(out _, isInitSent: true);
        _sut.CloseLastRun(crashedAt: null);
        _time.Advance(UsageSessionTracker.MaxUpdateAge + TimeSpan.FromMinutes(1));

        // Act
        await _sut.SendPendingAsync(() => true, CancellationToken.None);

        // Assert
        _sendHandler.ReceivedCalls().ShouldBeEmpty();
        _store.Record.ShouldNotBeNull().Pending.ShouldBeEmpty();
    }

    [Fact]
    public async Task SendPendingAsync_AHandlerThatThrows_KeepsTheQueueAndLogsAnError()
    {
        // Arrange
        _sendHandler.Handle(Arg.Any<SendUsageSessionCommand>(), Arg.Any<CancellationToken>())
            .Returns<ValueTask<Result>>(_ => throw new InvalidOperationException("a bug"));
        _sut.Begin(Version);

        // Act
        await _sut.SendPendingAsync(() => true, CancellationToken.None);

        // Assert
        _store.Record.ShouldNotBeNull().Pending.ShouldHaveSingleItem();
        _loggerFactory.Entries.ShouldContain(entry => entry.Level == LogLevel.Error);
    }

    [Fact]
    public async Task SendPendingAsync_AWriteThatFails_StillSendsTheRestOfTheQueueThisRun()
    {
        // Arrange: the record holds in memory, and the next start reads what the file still holds.
        AnswerEverySend(Result.Success());
        StartedSession(out _, isInitSent: true);
        _sut.CloseLastRun(crashedAt: null);
        _sut.Begin(Version);
        _store.WriteFails = true;

        // Act
        await _sut.SendPendingAsync(() => true, CancellationToken.None);

        // Assert
        _sendHandler.ReceivedCalls().Count().ShouldBe(2);
    }

    public UsageSessionTrackerTests()
    {
        _sut = new UsageSessionTracker(_store, _sendHandler, _time, _loggerFactory.CreateLogger<UsageSessionTracker>());
    }

    private UsageSessionState StartedSession(out Guid installationId, bool isInitSent = false, DateTimeOffset? endedAt = null)
    {
        installationId = Guid.NewGuid();
        UsageSessionState session = new(Guid.NewGuid(), Start, endedAt, isInitSent);
        List<UsageSessionUpdate> pending = isInitSent
            ? []
            : [new UsageSessionUpdate(session.SessionId, installationId, Init: true, Start, Start, UsageSessionStatus.Ok, 0, Version)];
        _store.Record = new UsageSessionRecord(Version, installationId, session, pending);
        return session;
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            await Task.Delay(TimeSpan.FromMilliseconds(5), timeout.Token);
        }
    }

    private void AnswerEverySend(Result answer) =>
        _sendHandler.Handle(Arg.Any<SendUsageSessionCommand>(), Arg.Any<CancellationToken>()).Returns(answer);
}
