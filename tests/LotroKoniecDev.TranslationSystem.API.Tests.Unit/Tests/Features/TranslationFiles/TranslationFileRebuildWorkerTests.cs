using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using LotroKoniecDev.Tests.Shared;
using LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;
using LotroKoniecDev.TranslationSystem.API.Features.Progress;
using LotroKoniecDev.TranslationSystem.API.Features.TranslationFiles;
using LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared;
using LotroKoniecDev.TranslationSystem.Contracts.Progress;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Features.TranslationFiles;

public sealed class TranslationFileRebuildWorkerTests
{
    private static readonly TimeSpan ConvergenceTimeout = TimeSpan.FromSeconds(10);

    private readonly TranslationFileRebuildScheduler _scheduler = new();
    private readonly CapturingLoggerFactory _loggerFactory = new();

    private TranslationFileRebuildWorker CreateWorker(
        IPrecomputedTranslationFileProjector projector,
        TimeSpan? debounceWindow = null,
        PublicProgressSnapshot? publicProgress = null,
        CatalogProgressSnapshot? catalogProgress = null,
        TimeProvider? timeProvider = null)
        => new(
            _scheduler,
            projector,
            publicProgress ?? PublicProgressTestData.CreateSnapshot(() => PublicProgressTestData.CatalogOf(approvedRows: 1)),
            catalogProgress ?? CatalogProgressTestData.CreateSnapshot(() => CatalogProgressTestData.QuestWith(approvedTexts: 1)),
            timeProvider ?? TimeProvider.System,
            Microsoft.Extensions.Options.Options.Create(new TranslationFileRebuildSettings
            {
                DebounceWindow = debounceWindow ?? TimeSpan.FromMilliseconds(50),
            }),
            _loggerFactory.CreateLogger<TranslationFileRebuildWorker>());

    private async Task WaitUntilIdleAsync()
    {
        using CancellationTokenSource timeout = new(ConvergenceTimeout);
        while (_scheduler.PendingCount > 0)
        {
            await Task.Delay(10, timeout.Token);
        }
    }

    [Fact]
    public async Task ExecuteAsync_BurstOfSignals_ShouldCoalesceIntoOneRebuild()
    {
        // Arrange: five approves land within one debounce window.
        RecordingProjector projector = new();
        using TranslationFileRebuildWorker worker = CreateWorker(projector);
        for (int signal = 0; signal < 5; signal++)
        {
            _scheduler.Schedule("pl");
        }

        // Act
        await worker.StartAsync(CancellationToken.None);
        await projector.FirstCompletedRebuild.WaitAsync(ConvergenceTimeout);
        await WaitUntilIdleAsync();
        await worker.StopAsync(CancellationToken.None);

        // Assert
        projector.CallCount.ShouldBe(1);
        projector.Languages.ShouldBe(["pl"]);
        _scheduler.PendingCount.ShouldBe(0);
    }

    [Fact]
    public async Task ExecuteAsync_SignalsForDistinctLanguages_ShouldRebuildEachOnce()
    {
        // Arrange: dirty signals for two languages inside one window.
        RecordingProjector projector = new();
        using TranslationFileRebuildWorker worker = CreateWorker(projector);
        _scheduler.Schedule("pl");
        _scheduler.Schedule("en");
        _scheduler.Schedule("pl");

        // Act
        await worker.StartAsync(CancellationToken.None);
        await projector.FirstCompletedRebuild.WaitAsync(ConvergenceTimeout);
        await WaitUntilIdleAsync();
        await worker.StopAsync(CancellationToken.None);

        // Assert
        projector.CallCount.ShouldBe(2);
        projector.Languages.Order().ShouldBe(["en", "pl"]);
    }

    [Fact]
    public async Task ExecuteAsync_WhenRebuildFails_ShouldRescheduleUntilTheArtifactConverges()
    {
        // Arrange: the first rebuild attempt hits a transient fault.
        RecordingProjector projector = new(failuresBeforeSuccess: 1);
        using TranslationFileRebuildWorker worker = CreateWorker(projector);
        _scheduler.Schedule("pl");

        // Act
        await worker.StartAsync(CancellationToken.None);
        await projector.FirstCompletedRebuild.WaitAsync(ConvergenceTimeout);
        await WaitUntilIdleAsync();
        await worker.StopAsync(CancellationToken.None);

        // Assert: a signal is done only once a rebuild succeeded.
        projector.CallCount.ShouldBe(2);
        _scheduler.PendingCount.ShouldBe(0);
    }

    [Fact]
    public async Task ExecuteAsync_WhenRebuildThrowsCancellationWhileHostIsRunning_ShouldRescheduleInsteadOfStopping()
    {
        // Arrange: a cancelled database command while the host runs; only a shutdown cancellation may
        // leave the loop.
        RecordingProjector projector = new(
            failuresBeforeSuccess: 1,
            faultFactory: () => new OperationCanceledException("Transient command cancellation."));
        using TranslationFileRebuildWorker worker = CreateWorker(projector);
        _scheduler.Schedule("pl");

        // Act
        await worker.StartAsync(CancellationToken.None);
        await projector.FirstCompletedRebuild.WaitAsync(ConvergenceTimeout);
        await WaitUntilIdleAsync();
        await worker.StopAsync(CancellationToken.None);

        // Assert
        projector.CallCount.ShouldBe(2);
        _scheduler.PendingCount.ShouldBe(0);
    }

    [Fact]
    public async Task ExecuteAsync_WithZeroDebounceWindow_ShouldStillRebuild()
    {
        // Arrange: zero is a valid setting that disables the coalescing wait entirely.
        RecordingProjector projector = new();
        using TranslationFileRebuildWorker worker = CreateWorker(projector, TimeSpan.Zero);
        _scheduler.Schedule("pl");

        // Act
        await worker.StartAsync(CancellationToken.None);
        await projector.FirstCompletedRebuild.WaitAsync(ConvergenceTimeout);
        await WaitUntilIdleAsync();
        await worker.StopAsync(CancellationToken.None);

        // Assert
        projector.CallCount.ShouldBe(1);
        _scheduler.PendingCount.ShouldBe(0);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldRebuildOnTheWorkerLifetimeToken()
    {
        // Arrange
        RecordingProjector projector = new();
        using TranslationFileRebuildWorker worker = CreateWorker(projector);
        _scheduler.Schedule("pl");

        // Act
        await worker.StartAsync(CancellationToken.None);
        await projector.FirstCompletedRebuild.WaitAsync(ConvergenceTimeout);
        bool cancelledWhileRunning = projector.LastToken.IsCancellationRequested;
        await worker.StopAsync(CancellationToken.None);

        // Assert: the host's token, so an aborted request can never cancel a scheduled rebuild.
        cancelledWhileRunning.ShouldBeFalse();
        projector.LastToken.IsCancellationRequested.ShouldBeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_AfterARebuild_ShouldCountTheHomePageNumbersAgain()
    {
        // Arrange
        int counts = 0;
        PublicProgressSnapshot publicProgress = PublicProgressTestData.CreateSnapshot(
            () => PublicProgressTestData.CatalogOf(approvedRows: ++counts));
        await publicProgress.GetAsync(CancellationToken.None);
        using TranslationFileRebuildWorker worker = CreateWorker(new RecordingProjector(), publicProgress: publicProgress);
        _scheduler.Schedule("pl");

        // Act
        await worker.StartAsync(CancellationToken.None);
        await WaitUntilIdleAsync();
        await worker.StopAsync(CancellationToken.None);

        // Assert
        (await publicProgress.GetAsync(CancellationToken.None)).Total.ShouldBe(2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_WhenTheCountFails_ShouldKeepTheOldNumbersAndCountAgainWithoutARebuild(bool faultIsACancellation)
    {
        // Arrange: a cancelled database command while the host runs is a failure like any other.
        Exception fault = faultIsACancellation
            ? new OperationCanceledException("Transient command cancellation.")
            : new InvalidOperationException("The database is down.");
        int counts = 0;
        PublicProgressResponse? heldAfterTheFault = null;
        PublicProgressSnapshot? publicProgress = null;
        publicProgress = PublicProgressTestData.CreateSnapshot(() =>
        {
            counts++;
            if (counts == 2)
            {
                throw fault;
            }

            if (counts == 3)
            {
                heldAfterTheFault = publicProgress!.GetAsync(CancellationToken.None).GetAwaiter().GetResult();
            }

            return PublicProgressTestData.CatalogOf(approvedRows: counts);
        });
        await publicProgress.GetAsync(CancellationToken.None);
        RecordingProjector projector = new();
        using TranslationFileRebuildWorker worker = CreateWorker(projector, publicProgress: publicProgress);
        _scheduler.Schedule("pl");

        // Act
        await worker.StartAsync(CancellationToken.None);
        await WaitUntilIdleAsync();
        await worker.StopAsync(CancellationToken.None);

        // Assert
        projector.CallCount.ShouldBe(1);
        counts.ShouldBe(3);
        heldAfterTheFault.ShouldNotBeNull().Total.ShouldBe(1);
        (await publicProgress.GetAsync(CancellationToken.None)).Total.ShouldBe(3);
        CapturingLoggerFactory.LogEntry warning =
            _loggerFactory.Entries.Where(entry => entry.Level >= LogLevel.Warning).ShouldHaveSingleItem();
        warning.Level.ShouldBe(LogLevel.Warning);
        warning.EventId.Id.ShouldBe(EventIds.PublicProgressCountFailed);
        warning.Exception.ShouldBe(fault);
    }

    [Fact]
    public async Task ExecuteAsync_WhenTheRebuildFails_ShouldStillCountTheHomePageNumbers()
    {
        // Arrange: a file that cannot be built must not hold the numbers back.
        int counts = 0;
        PublicProgressSnapshot publicProgress = PublicProgressTestData.CreateSnapshot(
            () => PublicProgressTestData.CatalogOf(approvedRows: ++counts));
        RecordingProjector projector = new(failuresBeforeSuccess: 1);
        using TranslationFileRebuildWorker worker = CreateWorker(projector, publicProgress: publicProgress);
        _scheduler.Schedule("pl");

        // Act
        await worker.StartAsync(CancellationToken.None);
        await WaitUntilIdleAsync();
        await worker.StopAsync(CancellationToken.None);

        // Assert
        projector.CallCount.ShouldBe(2);
        counts.ShouldBe(2);
    }

    [Fact]
    public async Task ExecuteAsync_WhenOnlyTheNumbersChanged_ShouldCountOnceAndRebuildNoFile()
    {
        // Arrange: three saves within one debounce window.
        int counts = 0;
        PublicProgressSnapshot publicProgress = PublicProgressTestData.CreateSnapshot(
            () => PublicProgressTestData.CatalogOf(approvedRows: ++counts));
        await publicProgress.GetAsync(CancellationToken.None);
        RecordingProjector projector = new();
        using TranslationFileRebuildWorker worker = CreateWorker(projector, publicProgress: publicProgress);
        _scheduler.ScheduleRefresh();
        _scheduler.ScheduleRefresh();
        _scheduler.ScheduleRefresh();

        // Act
        await worker.StartAsync(CancellationToken.None);
        await WaitUntilIdleAsync();
        await worker.StopAsync(CancellationToken.None);

        // Assert
        projector.CallCount.ShouldBe(0);
        counts.ShouldBe(2);
        (await publicProgress.GetAsync(CancellationToken.None)).Total.ShouldBe(2);
        _scheduler.PendingCount.ShouldBe(0);
    }

    [Fact]
    public async Task ExecuteAsync_WhenASaveAndAnApprovalComeTogether_ShouldRebuildOnceAndCountOnce()
    {
        // Arrange
        int counts = 0;
        PublicProgressSnapshot publicProgress = PublicProgressTestData.CreateSnapshot(
            () => PublicProgressTestData.CatalogOf(approvedRows: ++counts));
        RecordingProjector projector = new();
        using TranslationFileRebuildWorker worker = CreateWorker(projector, publicProgress: publicProgress);
        _scheduler.ScheduleRefresh();
        _scheduler.Schedule("pl");

        // Act
        await worker.StartAsync(CancellationToken.None);
        await WaitUntilIdleAsync();
        await worker.StopAsync(CancellationToken.None);

        // Assert
        projector.Languages.ShouldBe(["pl"]);
        counts.ShouldBe(1);
        _scheduler.PendingCount.ShouldBe(0);
    }

    [Fact]
    public async Task ExecuteAsync_WhenASaveComesWithTwoApprovals_ShouldLogOnlyTheApprovalsAsSignalsOfTheRebuild()
    {
        // Arrange
        using TranslationFileRebuildWorker worker = CreateWorker(new RecordingProjector());
        _scheduler.ScheduleRefresh();
        _scheduler.Schedule("pl");
        _scheduler.Schedule("pl");

        // Act
        await worker.StartAsync(CancellationToken.None);
        await WaitUntilIdleAsync();
        await worker.StopAsync(CancellationToken.None);

        // Assert
        _loggerFactory.Entries
            .Where(entry => entry.EventId.Id == EventIds.TranslationFileRebuildCompleted)
            .ShouldHaveSingleItem()
            .Message.ShouldContain("'pl' rebuilt (2 coalesced write signal(s))");
    }

    [Fact]
    public async Task ExecuteAsync_WhenASaveSignalsDuringTheCount_ShouldCountAgainAfterIt()
    {
        // Arrange: the running count may not see that save.
        int counts = 0;
        PublicProgressSnapshot publicProgress = PublicProgressTestData.CreateSnapshot(() =>
        {
            counts++;
            if (counts == 2)
            {
                _scheduler.ScheduleRefresh();
            }

            return PublicProgressTestData.CatalogOf(approvedRows: counts);
        });
        await publicProgress.GetAsync(CancellationToken.None);
        using TranslationFileRebuildWorker worker = CreateWorker(new RecordingProjector(), publicProgress: publicProgress);
        _scheduler.ScheduleRefresh();

        // Act
        await worker.StartAsync(CancellationToken.None);
        await WaitUntilIdleAsync();
        await worker.StopAsync(CancellationToken.None);

        // Assert
        counts.ShouldBe(3);
        (await publicProgress.GetAsync(CancellationToken.None)).Total.ShouldBe(3);
    }

    [Fact]
    public async Task ExecuteAsync_DuringTheCount_ShouldStillHoldEverySignalAsPending()
    {
        // Arrange: whoever waits for zero must find the new numbers.
        int pendingDuringTheCount = 0;
        PublicProgressSnapshot publicProgress = PublicProgressTestData.CreateSnapshot(() =>
        {
            pendingDuringTheCount = _scheduler.PendingCount;
            return PublicProgressTestData.CatalogOf(approvedRows: 1);
        });
        using TranslationFileRebuildWorker worker = CreateWorker(new RecordingProjector(), publicProgress: publicProgress);
        _scheduler.Schedule("pl");
        _scheduler.ScheduleRefresh();

        // Act
        await worker.StartAsync(CancellationToken.None);
        await WaitUntilIdleAsync();
        await worker.StopAsync(CancellationToken.None);

        // Assert
        pendingDuringTheCount.ShouldBe(2);
    }

    [Fact]
    public async Task ExecuteAsync_WhenTheHostStopsDuringTheCount_ShouldStopTheCountAndLogNoWarning()
    {
        // Arrange
        int counts = 0;
        TranslationFileRebuildWorker? worker = null;
        TaskCompletionSource<Task> stopping = new(TaskCreationOptions.RunContinuationsAsynchronously);
        PublicProgressSnapshot publicProgress = PublicProgressTestData.CreateSnapshot(() =>
        {
            counts++;
            if (counts == 2)
            {
                stopping.SetResult(worker!.StopAsync(CancellationToken.None));
            }

            return PublicProgressTestData.CatalogOf(approvedRows: counts);
        });
        await publicProgress.GetAsync(CancellationToken.None);
        worker = CreateWorker(new RecordingProjector(), publicProgress: publicProgress);
        _scheduler.Schedule("pl");

        // Act
        await worker.StartAsync(CancellationToken.None);
        Task stopped = await stopping.Task.WaitAsync(ConvergenceTimeout);
        await stopped.WaitAsync(ConvergenceTimeout);
        worker.Dispose();

        // Assert
        (await publicProgress.GetAsync(CancellationToken.None)).Total.ShouldBe(1);
        _loggerFactory.Entries.ShouldAllBe(entry => entry.Level < LogLevel.Warning);
    }

    [Fact]
    public async Task ExecuteAsync_ABurstOfApprovalsAndAnImport_ShouldCountTheCatalogOnceAndLast()
    {
        // Arrange
        List<string> callOrder = [];
        RecordingProjector projector = new();
        PublicProgressSnapshot publicProgress = PublicProgressTestData.CreateSnapshot(() =>
        {
            callOrder.Add($"home page after {projector.CallCount} rebuild(s)");
            return PublicProgressTestData.CatalogOf(approvedRows: 1);
        });
        CatalogProgressSnapshot catalogProgress = CatalogProgressTestData.CreateSnapshot(() =>
        {
            callOrder.Add("catalog");
            return CatalogProgressTestData.QuestWith(approvedTexts: 2);
        });
        using TranslationFileRebuildWorker worker =
            CreateWorker(projector, publicProgress: publicProgress, catalogProgress: catalogProgress);
        _scheduler.Schedule("pl");
        _scheduler.ScheduleCatalogCount();
        _scheduler.Schedule("pl");
        _scheduler.ScheduleRefresh();

        // Act
        await worker.StartAsync(CancellationToken.None);
        await WaitUntilIdleAsync();
        await worker.StopAsync(CancellationToken.None);

        // Assert
        callOrder.ShouldBe(["home page after 1 rebuild(s)", "catalog"]);
        _scheduler.PendingCount.ShouldBe(0);
    }

    [Fact]
    public async Task ExecuteAsync_WhenOnlyASaveCame_ShouldNotCountTheCatalog()
    {
        // Arrange: a save never changes the approved count or the total, and this count is the heaviest one.
        int catalogCounts = 0;
        CatalogProgressSnapshot catalogProgress = CatalogProgressTestData.CreateSnapshot(
            () => CatalogProgressTestData.QuestWith(approvedTexts: ++catalogCounts));
        using TranslationFileRebuildWorker worker = CreateWorker(new RecordingProjector(), catalogProgress: catalogProgress);
        _scheduler.ScheduleRefresh();
        _scheduler.ScheduleRefresh();

        // Act
        await worker.StartAsync(CancellationToken.None);
        await WaitUntilIdleAsync();
        await worker.StopAsync(CancellationToken.None);

        // Assert
        catalogCounts.ShouldBe(0);
    }

    [Fact]
    public async Task ExecuteAsync_AfterACatalogImport_ShouldCountTheCatalogAndRebuildNoFile()
    {
        // Arrange
        int catalogCounts = 0;
        CatalogProgressSnapshot catalogProgress = CatalogProgressTestData.CreateSnapshot(
            () => CatalogProgressTestData.QuestWith(approvedTexts: ++catalogCounts));
        await catalogProgress.GetAsync(CancellationToken.None);
        RecordingProjector projector = new();
        using TranslationFileRebuildWorker worker = CreateWorker(projector, catalogProgress: catalogProgress);
        _scheduler.ScheduleCatalogCount();

        // Act
        await worker.StartAsync(CancellationToken.None);
        await WaitUntilIdleAsync();
        await worker.StopAsync(CancellationToken.None);

        // Assert
        projector.CallCount.ShouldBe(0);
        (await catalogProgress.GetAsync(CancellationToken.None)).ByEntry[("Quest", 1)].Approved.ShouldBe(2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_WhenTheCatalogCountFails_ShouldKeepTheOldNumbersAndCountAgainAlone(bool faultIsACancellation)
    {
        // Arrange: a cancelled database command while the host runs is a failure like any other.
        Exception fault = faultIsACancellation
            ? new OperationCanceledException("Transient command cancellation.")
            : new InvalidOperationException("The database is down.");
        int catalogCounts = 0;
        int? heldAfterTheFault = null;
        CatalogProgressSnapshot? catalogProgress = null;
        catalogProgress = CatalogProgressTestData.CreateSnapshot(() =>
        {
            catalogCounts++;
            if (catalogCounts == 2)
            {
                throw fault;
            }

            if (catalogCounts == 3)
            {
                heldAfterTheFault =
                    catalogProgress!.GetAsync(CancellationToken.None).GetAwaiter().GetResult().ByEntry[("Quest", 1)].Approved;
            }

            return CatalogProgressTestData.QuestWith(approvedTexts: catalogCounts);
        });
        await catalogProgress.GetAsync(CancellationToken.None);
        RecordingProjector projector = new();
        using TranslationFileRebuildWorker worker = CreateWorker(projector, catalogProgress: catalogProgress);
        _scheduler.Schedule("pl");

        // Act
        await worker.StartAsync(CancellationToken.None);
        await WaitUntilIdleAsync();
        await worker.StopAsync(CancellationToken.None);

        // Assert
        projector.CallCount.ShouldBe(1);
        catalogCounts.ShouldBe(3);
        heldAfterTheFault.ShouldBe(1);
        (await catalogProgress.GetAsync(CancellationToken.None)).ByEntry[("Quest", 1)].Approved.ShouldBe(3);
        CapturingLoggerFactory.LogEntry warning =
            _loggerFactory.Entries.Where(entry => entry.Level >= LogLevel.Warning).ShouldHaveSingleItem();
        warning.Level.ShouldBe(LogLevel.Warning);
        warning.EventId.Id.ShouldBe(EventIds.CatalogProgressCountFailed);
        warning.Exception.ShouldBe(fault);
    }

    [Fact]
    public async Task ExecuteAsync_WhenTheCatalogCountNeverSucceeds_ShouldWaitLongerAfterEachFailureUpToAnHour()
    {
        // Arrange: a count that always runs into the time limit must not keep a small database busy. Such a count
        // takes about 2 minutes, longer than the first pauses. A pause must start when the count ends.
        int[] pausesInSeconds = [30, 60, 120, 240, 480, 960, 1_920, 3_600, 3_600];
        TimerWatchingTimeProvider clock = new();
        int catalogCounts = 0;
        CatalogProgressSnapshot catalogProgress = CatalogProgressTestData.CreateSnapshot(() =>
        {
            Interlocked.Increment(ref catalogCounts);
            clock.Advance(TimeSpan.FromMinutes(2));
            throw new TimeoutException("The statement took too long.");
        });
        using TranslationFileRebuildWorker worker =
            CreateWorker(new RecordingProjector(), TimeSpan.Zero, catalogProgress: catalogProgress, timeProvider: clock);
        _scheduler.ScheduleCatalogCount();

        // Act
        await worker.StartAsync(CancellationToken.None);
        List<(int Counts, int WakeUps)> beforeEachRetry = [];
        foreach (int pause in pausesInSeconds)
        {
            await clock.WaitForNextTimerAsync();
            clock.Advance(TimeSpan.FromSeconds(pause - 1));
            beforeEachRetry.Add((Volatile.Read(ref catalogCounts), clock.WakeUps));
            clock.Advance(TimeSpan.FromSeconds(1));
        }

        await clock.WaitForNextTimerAsync();
        await worker.StopAsync(CancellationToken.None);

        // Assert: the first retry has no pause, so two counts come before the first timer.
        beforeEachRetry.ShouldBe([.. pausesInSeconds.Select((_, retry) => (retry + 2, retry))]);
        catalogCounts.ShouldBe(pausesInSeconds.Length + 2);
        string[] warnings =
        [
            .. _loggerFactory.Entries
                .Where(entry => entry.EventId.Id == EventIds.CatalogProgressCountFailed)
                .Select(entry => entry.Message)
        ];
        warnings.Length.ShouldBe(catalogCounts);
        warnings.Take(4).Select(message => Regex.Match(message, @"\((\d+) failure.* after (\d+) s ").Groups)
            .Select(groups => (groups[1].Value, groups[2].Value))
            .ShouldBe([("1", "0"), ("2", "30"), ("3", "60"), ("4", "120")]);
    }

    [Fact]
    public async Task ExecuteAsync_WhenAWriteComesDuringThePause_ShouldCountAtOnceAndForgetTheFailures()
    {
        // Arrange: counts 1, 2 and 4 fail. Count 4 follows a good one, so its retry has no pause either.
        TimerWatchingTimeProvider clock = new();
        int catalogCounts = 0;
        CatalogProgressSnapshot catalogProgress = CatalogProgressTestData.CreateSnapshot(() =>
            Interlocked.Increment(ref catalogCounts) is 1 or 2 or 4
                ? throw new TimeoutException("The statement took too long.")
                : CatalogProgressTestData.QuestWith(approvedTexts: catalogCounts));
        using TranslationFileRebuildWorker worker =
            CreateWorker(new RecordingProjector(), TimeSpan.Zero, catalogProgress: catalogProgress, timeProvider: clock);
        _scheduler.ScheduleCatalogCount();
        await worker.StartAsync(CancellationToken.None);
        await clock.WaitForNextTimerAsync();

        // Act
        _scheduler.Schedule("pl");
        await WaitUntilIdleAsync();
        int countsAfterTheFirstWrite = catalogCounts;
        _scheduler.Schedule("pl");
        await WaitUntilIdleAsync();
        clock.Advance(TimeSpan.FromHours(2));
        await worker.StopAsync(CancellationToken.None);

        // Assert
        countsAfterTheFirstWrite.ShouldBe(3);
        catalogCounts.ShouldBe(5);
        clock.WakeUps.ShouldBe(0);
    }

    [Fact]
    public async Task ExecuteAsync_WhenASaveComesDuringThePause_ShouldKeepThePause()
    {
        // Arrange
        TimerWatchingTimeProvider clock = new();
        int catalogCounts = 0;
        CatalogProgressSnapshot catalogProgress = CatalogProgressTestData.CreateSnapshot(() =>
            Interlocked.Increment(ref catalogCounts) < 3
                ? throw new TimeoutException("The statement took too long.")
                : CatalogProgressTestData.QuestWith(approvedTexts: catalogCounts));
        using TranslationFileRebuildWorker worker =
            CreateWorker(new RecordingProjector(), TimeSpan.Zero, catalogProgress: catalogProgress, timeProvider: clock);
        _scheduler.ScheduleCatalogCount();
        await worker.StartAsync(CancellationToken.None);
        await clock.WaitForNextTimerAsync();
        clock.Advance(TimeSpan.FromSeconds(20));

        // Act
        _scheduler.ScheduleRefresh();
        await clock.WaitForNextTimerAsync();
        int countsAfterTheSave = catalogCounts;
        clock.Advance(TimeSpan.FromSeconds(10));
        (await WaitForAsync(() => Volatile.Read(ref catalogCounts) == 3)).ShouldBeTrue();
        await worker.StopAsync(CancellationToken.None);

        // Assert
        countsAfterTheSave.ShouldBe(2);
        clock.WakeUps.ShouldBe(1);
    }

    [Fact]
    public async Task ExecuteAsync_WhenTheCountOfAWriteFailsDuringThePause_ShouldStartALongerPause()
    {
        // Arrange: two failures plan a retry in 30 s.
        TimerWatchingTimeProvider clock = new();
        int catalogCounts = 0;
        CatalogProgressSnapshot catalogProgress = CatalogProgressTestData.CreateSnapshot(() =>
        {
            Interlocked.Increment(ref catalogCounts);
            throw new TimeoutException("The statement took too long.");
        });
        using TranslationFileRebuildWorker worker =
            CreateWorker(new RecordingProjector(), TimeSpan.Zero, catalogProgress: catalogProgress, timeProvider: clock);
        _scheduler.ScheduleCatalogCount();
        await worker.StartAsync(CancellationToken.None);
        await clock.WaitForNextTimerAsync();
        clock.Advance(TimeSpan.FromSeconds(20));

        // Act
        _scheduler.Schedule("pl");
        await clock.WaitForNextTimerAsync();
        int countsAfterTheWrite = Volatile.Read(ref catalogCounts);
        clock.Advance(TimeSpan.FromSeconds(59));
        int wakeUpsBeforeThePauseEnds = clock.WakeUps;
        clock.Advance(TimeSpan.FromSeconds(1));
        await clock.WaitForNextTimerAsync();
        await worker.StopAsync(CancellationToken.None);

        // Assert
        (countsAfterTheWrite, wakeUpsBeforeThePauseEnds, catalogCounts).ShouldBe((3, 0, 4));
    }

    [Fact]
    public async Task ExecuteAsync_WhenTheRetryComesDueDuringARound_ShouldCountRightAfterThatRound()
    {
        // Arrange: a save starts the third round before the retry is due, and its home page count ends after that time.
        TimerWatchingTimeProvider clock = new();
        int homePageCounts = 0;
        PublicProgressSnapshot publicProgress = PublicProgressTestData.CreateSnapshot(() =>
        {
            if (++homePageCounts == 3)
            {
                clock.Advance(TimeSpan.FromSeconds(31));
            }

            return PublicProgressTestData.CatalogOf(approvedRows: 1);
        });
        int catalogCounts = 0;
        CatalogProgressSnapshot catalogProgress = CatalogProgressTestData.CreateSnapshot(() =>
            Interlocked.Increment(ref catalogCounts) < 3
                ? throw new TimeoutException("The statement took too long.")
                : CatalogProgressTestData.QuestWith(approvedTexts: catalogCounts));
        using TranslationFileRebuildWorker worker =
            CreateWorker(new RecordingProjector(), TimeSpan.Zero, publicProgress, catalogProgress, clock);
        _scheduler.ScheduleCatalogCount();
        await worker.StartAsync(CancellationToken.None);
        await clock.WaitForNextTimerAsync();

        // Act
        _scheduler.ScheduleRefresh();
        bool countedAgain = await WaitForAsync(() => Volatile.Read(ref catalogCounts) == 3);
        await worker.StopAsync(CancellationToken.None);

        // Assert
        countedAgain.ShouldBeTrue();
        homePageCounts.ShouldBe(4);
        clock.WakeUps.ShouldBe(0);
    }

    [Fact]
    public async Task ExecuteAsync_WhenTheRebuildAndTheHomePageCountFail_ShouldCountTheCatalogOnlyOnce()
    {
        // Arrange: each of the two is scheduled again without the catalog, whose count of the first round is good.
        int homePageCounts = 0;
        PublicProgressSnapshot publicProgress = PublicProgressTestData.CreateSnapshot(() =>
            ++homePageCounts == 1
                ? throw new InvalidOperationException("The database is down.")
                : PublicProgressTestData.CatalogOf(approvedRows: 1));
        int catalogCounts = 0;
        CatalogProgressSnapshot catalogProgress = CatalogProgressTestData.CreateSnapshot(
            () => CatalogProgressTestData.QuestWith(approvedTexts: ++catalogCounts));
        RecordingProjector projector = new(failuresBeforeSuccess: 2);
        using TranslationFileRebuildWorker worker =
            CreateWorker(projector, publicProgress: publicProgress, catalogProgress: catalogProgress);
        _scheduler.Schedule("pl");

        // Act
        await worker.StartAsync(CancellationToken.None);
        await WaitUntilIdleAsync();
        await worker.StopAsync(CancellationToken.None);

        // Assert
        projector.CallCount.ShouldBe(3);
        catalogCounts.ShouldBe(1);
    }

    [Fact]
    public async Task ExecuteAsync_DuringTheCatalogCount_ShouldStillHoldEverySignalAsPending()
    {
        // Arrange: whoever waits for zero must find the new numbers.
        int pendingDuringTheCount = 0;
        CatalogProgressSnapshot catalogProgress = CatalogProgressTestData.CreateSnapshot(() =>
        {
            pendingDuringTheCount = _scheduler.PendingCount;
            return CatalogProgressTestData.QuestWith(approvedTexts: 1);
        });
        using TranslationFileRebuildWorker worker = CreateWorker(new RecordingProjector(), catalogProgress: catalogProgress);
        _scheduler.Schedule("pl");
        _scheduler.ScheduleCatalogCount();

        // Act
        await worker.StartAsync(CancellationToken.None);
        await WaitUntilIdleAsync();
        await worker.StopAsync(CancellationToken.None);

        // Assert
        pendingDuringTheCount.ShouldBe(2);
    }

    [Fact]
    public async Task ExecuteAsync_WhenTheHostStopsDuringTheCatalogCount_ShouldStopTheCountAndLogNoWarning()
    {
        // Arrange
        int catalogCounts = 0;
        TranslationFileRebuildWorker? worker = null;
        TaskCompletionSource<Task> stopping = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CatalogProgressSnapshot catalogProgress = CatalogProgressTestData.CreateSnapshot(() =>
        {
            catalogCounts++;
            if (catalogCounts == 2)
            {
                stopping.SetResult(worker!.StopAsync(CancellationToken.None));
            }

            return CatalogProgressTestData.QuestWith(approvedTexts: catalogCounts);
        });
        await catalogProgress.GetAsync(CancellationToken.None);
        worker = CreateWorker(new RecordingProjector(), catalogProgress: catalogProgress);
        _scheduler.ScheduleCatalogCount();

        // Act
        await worker.StartAsync(CancellationToken.None);
        Task stopped = await stopping.Task.WaitAsync(ConvergenceTimeout);
        await stopped.WaitAsync(ConvergenceTimeout);
        worker.Dispose();

        // Assert
        (await catalogProgress.GetAsync(CancellationToken.None)).ByEntry[("Quest", 1)].Approved.ShouldBe(1);
        _loggerFactory.Entries.ShouldAllBe(entry => entry.Level < LogLevel.Warning);
    }

    private static async Task<bool> WaitForAsync(Func<bool> condition)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + ConvergenceTimeout;
        while (!condition() && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        return condition();
    }

    private sealed class RecordingProjector : IPrecomputedTranslationFileProjector
    {
        private readonly int _failuresBeforeSuccess;
        private readonly Func<Exception> _faultFactory;
        private readonly ConcurrentQueue<string> _languages = new();
        private readonly TaskCompletionSource _firstCompletedRebuild =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private int _callCount;

        public RecordingProjector(int failuresBeforeSuccess = 0, Func<Exception>? faultFactory = null)
        {
            _failuresBeforeSuccess = failuresBeforeSuccess;
            _faultFactory = faultFactory ?? (() => new InvalidOperationException("Transient rebuild failure."));
        }

        public int CallCount => Volatile.Read(ref _callCount);

        public IReadOnlyList<string> Languages => [.. _languages];

        public CancellationToken LastToken { get; private set; }

        /// <summary>Failed attempts do not count.</summary>
        public Task FirstCompletedRebuild => _firstCompletedRebuild.Task;

        public Task RebuildAsync(string language, CancellationToken cancellationToken)
        {
            int call = Interlocked.Increment(ref _callCount);
            _languages.Enqueue(language);
            LastToken = cancellationToken;

            if (call <= _failuresBeforeSuccess)
            {
                throw _faultFactory();
            }

            _firstCompletedRebuild.TrySetResult();
            return Task.CompletedTask;
        }
    }
}
