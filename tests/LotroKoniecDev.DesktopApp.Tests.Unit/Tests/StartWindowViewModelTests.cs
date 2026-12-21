using LotroKoniecDev.Application;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.Messaging;
using LotroKoniecDev.Application.Features.AppUpdating;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation.Start;
using LotroKoniecDev.DesktopApp.Presentation.ViewModels;
using LotroKoniecDev.DesktopApp.Tests.Unit.Shared;
using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Tests;

/// <summary>
/// The start window's update (spec 0016): the check, and the install with no question, before the main
/// window exists (owner decision of 2026-12-08 on #1679). It runs on the session's UI thread, where the
/// app runs it, so the progress bar's posts and the stage reports land as they do in the app.
/// </summary>
[Collection(HeadlessSessionCollection.Name)]
public sealed class StartWindowViewModelTests
{
    private static readonly AvailableAppUpdate Update = new(
        new DesktopVersion(0, 3, 0),
        new Uri("https://github.com/koniecdev/LotroKoniecDev/releases/download/desktop-v0.3.0/LotroPoPolsku-Setup-0.3.0.exe"),
        new Uri("https://github.com/koniecdev/LotroKoniecDev/releases/download/desktop-v0.3.0/LotroPoPolsku-Setup-0.3.0.exe.sha256"));

    private readonly HeadlessSessionFixture _fixture;

    [Fact]
    public void Constructor_BeforeTheRun_ChecksAndSaysSoInPolish()
    {
        // Act
        StartWindowViewModel viewModel = ViewModelBuilder.StartWindow(ViewModelBuilder.DevelopmentBuildCheck());

        // Assert
        viewModel.Phase.ShouldBe(StartPhase.Checking);
        viewModel.StatusText.ShouldBe("Sprawdzam, czy jest nowa wersja…");
    }

    public static TheoryData<AppUpdateCheckResponse> AnswersWithNothingToSay() =>
    [
        AppUpdateCheckResponse.DevelopmentBuild(),
        AppUpdateCheckResponse.UpToDate()
    ];

    [Theory]
    [MemberData(nameof(AnswersWithNothingToSay))]
    public async Task RunAsync_NothingToInstall_HandsOverWithNothingToSay(AppUpdateCheckResponse response)
    {
        // Arrange
        ICommandHandler<InstallAppUpdateCommand, Result> install = Substitute.For<ICommandHandler<InstallAppUpdateCommand, Result>>();

        // Act
        StartOutcome outcome = await Run(ViewModelBuilder.StartWindow(ViewModelBuilder.CheckAnswering(response), install));

        // Assert
        outcome.ShouldBe(StartOutcome.HandOver(null));
        await install.DidNotReceive().Handle(Arg.Any<InstallAppUpdateCommand>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_AnyStart_PassesTheStampedVersionAndWhetherTheInstallerStartedIt(bool startedAfterFailedInstall)
    {
        // Arrange
        IQueryHandler<CheckForAppUpdateQuery, Result<AppUpdateCheckResponse>> check = ViewModelBuilder.DevelopmentBuildCheck();
        StartWindowViewModel viewModel = ViewModelBuilder.StartWindow(check, installedVersion: "0.2.7");

        // Act
        await Run(viewModel, startedAfterFailedInstall);

        // Assert: the query is the only place both go.
        await check.Received(1).Handle(new CheckForAppUpdateQuery("0.2.7", startedAfterFailedInstall), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunAsync_ANewerVersion_InstallsItWithNoQuestion()
    {
        // Arrange
        ICommandHandler<InstallAppUpdateCommand, Result> install =
            ViewModelBuilder.InstallAnswering(Result.Failure(DomainErrors.AppUpdate.InstallerFailed(5)));
        StartWindowViewModel viewModel = ViewModelBuilder.StartWindow(
            ViewModelBuilder.CheckAnswering(AppUpdateCheckResponse.UpdateAvailable(Update)), install);

        // Act
        await Run(viewModel);

        // Assert
        await install.Received(1).Handle(
            Arg.Is<InstallAppUpdateCommand>(command =>
                command.Version == Update.Version
                && command.InstallerUri == Update.InstallerUri
                && command.ChecksumUri == Update.ChecksumUri
                && command.Stage != null),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunAsync_TheInstallerEndsWithSuccessWhileTheAppRuns_EndsTheApp()
    {
        // Arrange: the installer starts the new version itself.
        StartWindowViewModel viewModel = ViewModelBuilder.StartWindow(
            ViewModelBuilder.CheckAnswering(AppUpdateCheckResponse.UpdateAvailable(Update)),
            ViewModelBuilder.InstallAnswering(Result.Success()));

        // Act
        StartOutcome outcome = await Run(viewModel);

        // Assert
        outcome.ShouldBe(StartOutcome.EndApp);
    }

    [Theory]
    [InlineData(DomainErrors.AppUpdate.NetworkErrorCode, "brak połączenia z GitHubem", false)]
    [InlineData(DomainErrors.AppUpdate.TimedOutCode, "GitHub nie odpowiedział na czas", false)]
    [InlineData(DomainErrors.AppUpdate.RateLimitedCode, "GitHub chwilowo ogranicza liczbę zapytań, spróbuj później", false)]
    [InlineData(DomainErrors.AppUpdate.UnexpectedStatusCode, "GitHub odpowiedział błędem", false)]
    [InlineData(DomainErrors.AppUpdate.HostRefusedCode, "odpowiedź przyszła spoza GitHuba", false)]
    [InlineData(DomainErrors.AppUpdate.ResponseTooLargeCode, "odpowiedź GitHuba jest za duża", false)]
    [InlineData(DomainErrors.AppUpdate.InvalidResponseCode, "GitHub odpowiedział w nieznanym formacie", false)]
    [InlineData(DomainErrors.AppUpdate.NoDesktopReleaseCode, "na GitHubie nie ma jeszcze wydania aplikacji", false)]
    [InlineData("Something.Else", "nieoczekiwany błąd", true)]
    public async Task RunAsync_AFailedCheck_HandsOverWithTheReasonInPolish(string code, string reason, bool isReportable)
    {
        // Arrange
        StartWindowViewModel viewModel = ViewModelBuilder.StartWindow(
            ViewModelBuilder.CheckAnswering(AppUpdateCheckResponse.CheckFailed(new Error(code, "english detail"))));

        // Act
        StartOutcome outcome = await Run(viewModel);

        // Assert
        outcome.EndsTheApp.ShouldBeFalse();
        outcome.Reason.ShouldBe($"Nie udało się sprawdzić aktualizacji: {reason}. Program działa dalej w wersji 0.2.0.");
        outcome.Failure.ShouldBe(isReportable ? new ErrorReportFailure("update the app", code, "english detail") : null);
    }

    [Fact]
    public async Task RunAsync_ACheckThatAnswersWithAFailure_OffersAReport()
    {
        // Arrange: a refused query is a bug of this app, and the handler answers it as a failed result.
        IQueryHandler<CheckForAppUpdateQuery, Result<AppUpdateCheckResponse>> check =
            Substitute.For<IQueryHandler<CheckForAppUpdateQuery, Result<AppUpdateCheckResponse>>>();
        check.Handle(Arg.Any<CheckForAppUpdateQuery>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure<AppUpdateCheckResponse>(new Error("CheckForAppUpdateQuery.Validation", "english detail")));

        // Act
        StartOutcome outcome = await Run(ViewModelBuilder.StartWindow(check));

        // Assert
        outcome.Failure.ShouldBe(new ErrorReportFailure("update the app", "CheckForAppUpdateQuery.Validation", "english detail"));
    }

    [Fact]
    public async Task RunAsync_ACheckThatThrows_HandsOverInsteadOfEndingTheApp()
    {
        // Arrange
        IQueryHandler<CheckForAppUpdateQuery, Result<AppUpdateCheckResponse>> check =
            Substitute.For<IQueryHandler<CheckForAppUpdateQuery, Result<AppUpdateCheckResponse>>>();
        check.Handle(Arg.Any<CheckForAppUpdateQuery>(), Arg.Any<CancellationToken>())
            .Returns<ValueTask<Result<AppUpdateCheckResponse>>>(_ => throw new InvalidOperationException("bug"));

        // Act
        StartOutcome outcome = await Run(ViewModelBuilder.StartWindow(check));

        // Assert
        outcome.EndsTheApp.ShouldBeFalse();
        outcome.Reason.ShouldBe("Nie udało się sprawdzić aktualizacji: nieoczekiwany błąd. Program działa dalej w wersji 0.2.0.");
        outcome.Failure.ShouldNotBeNull().Exception.ShouldNotBeNull().Type.ShouldBe("System.InvalidOperationException");
    }

    [Theory]
    [InlineData(DomainErrors.AppUpdate.NetworkErrorCode, "brak połączenia z GitHubem", false)]
    [InlineData(DomainErrors.AppUpdate.TimedOutCode, "GitHub nie odpowiedział na czas", false)]
    [InlineData(DomainErrors.AppUpdate.RateLimitedCode, "GitHub chwilowo ogranicza liczbę zapytań, spróbuj później", false)]
    [InlineData(DomainErrors.AppUpdate.UnexpectedStatusCode, "GitHub odpowiedział błędem", false)]
    [InlineData(DomainErrors.AppUpdate.HostRefusedCode, "odpowiedź przyszła spoza GitHuba", false)]
    [InlineData(DomainErrors.AppUpdate.ResponseTooLargeCode, "odpowiedź GitHuba jest za duża", false)]
    [InlineData(DomainErrors.AppUpdate.ChecksumFileInvalidCode, "plik z sumą kontrolną jest nieprawidłowy", false)]
    [InlineData(DomainErrors.AppUpdate.HashMismatchCode, "pobrany instalator nie zgadza się z sumą kontrolną", false)]
    [InlineData(DomainErrors.AppUpdate.SignatureInvalidCode, "brak ważnego podpisu autora programu", false)]
    [InlineData(DomainErrors.AppUpdate.FileSystemErrorCode, "błąd zapisu lub odczytu pliku na dysku (szczegóły w logu programu)", true)]
    [InlineData(DomainErrors.AppUpdate.InstallerStartFailedCode, "nie udało się uruchomić instalatora", false)]
    [InlineData("Something.Else", "nieoczekiwany błąd", true)]
    public async Task RunAsync_AFailedInstall_HandsOverWithTheReasonInPolish(string code, string reason, bool isReportable)
    {
        // Arrange
        StartWindowViewModel viewModel = ViewModelBuilder.StartWindow(
            ViewModelBuilder.CheckAnswering(AppUpdateCheckResponse.UpdateAvailable(Update)),
            ViewModelBuilder.InstallAnswering(Result.Failure(new Error(code, "english detail"))));

        // Act
        StartOutcome outcome = await Run(viewModel);

        // Assert
        outcome.EndsTheApp.ShouldBeFalse();
        outcome.Reason.ShouldBe($"Aktualizacja się nie udała: {reason}. Program działa dalej w wersji 0.2.0.");
        outcome.Failure.ShouldBe(isReportable ? new ErrorReportFailure("update the app", code, "english detail") : null);
    }

    [Fact]
    public async Task RunAsync_TheInstallerEndsWithAnError_PointsAtAnAntivirusAndOffersAReportWithTheInstallersLog()
    {
        // Arrange
        StartWindowViewModel viewModel = ViewModelBuilder.StartWindow(
            ViewModelBuilder.CheckAnswering(AppUpdateCheckResponse.UpdateAvailable(Update)),
            ViewModelBuilder.InstallAnswering(Result.Failure(DomainErrors.AppUpdate.InstallerFailed(5))));

        // Act
        StartOutcome outcome = await Run(viewModel);

        // Assert: never "turn it off" and never "download it by hand" (owner decision of 2026-12-08 on #1679, ADR-0080 §7).
        // The cause is in the installer's log, so the report carries that log (#1723).
        outcome.ShouldBe(StartOutcome.HandOver(
            "Aktualizacja się nie udała: instalator zakończył pracę z błędem (szczegóły w pliku update-install.log w folderze updates programu). "
            + "Częstą przyczyną jest program antywirusowy: sprawdź, czy nie blokuje „LOTRO po Polsku”. "
            + "Program działa dalej w wersji 0.2.0 i spróbuje ponownie przy następnym uruchomieniu.",
            new ErrorReportFailure(
                "update the app", DomainErrors.AppUpdate.InstallerFailedCode, "The installer ended with exit code 5. Version 0.3.0 was not installed."),
            ErrorReportLog.Installer));
    }

    [Fact]
    public async Task RunAsync_AnInstallThatThrows_HandsOverInsteadOfEndingTheApp()
    {
        // Arrange
        ICommandHandler<InstallAppUpdateCommand, Result> install = Substitute.For<ICommandHandler<InstallAppUpdateCommand, Result>>();
        install.Handle(Arg.Any<InstallAppUpdateCommand>(), Arg.Any<CancellationToken>())
            .Returns<ValueTask<Result>>(_ => throw new InvalidOperationException("bug"));
        StartWindowViewModel viewModel = ViewModelBuilder.StartWindow(
            ViewModelBuilder.CheckAnswering(AppUpdateCheckResponse.UpdateAvailable(Update)), install);

        // Act
        StartOutcome outcome = await Run(viewModel);

        // Assert
        outcome.EndsTheApp.ShouldBeFalse();
        outcome.Reason.ShouldBe("Aktualizacja się nie udała: nieoczekiwany błąd. Program działa dalej w wersji 0.2.0.");
        outcome.Failure.ShouldNotBeNull().Exception.ShouldNotBeNull().Type.ShouldBe("System.InvalidOperationException");
    }

    [Fact]
    public async Task RunAsync_AnUpdateSkippedAfterAFailedDownload_HandsOverWithWhyInPolishAndNoReport()
    {
        // Arrange
        StartWindowViewModel viewModel = ViewModelBuilder.StartWindow(
            ViewModelBuilder.CheckAnswering(AppUpdateCheckResponse.Skipped(AppUpdateRecordKind.DownloadFailed, "0.3.0")));

        // Act
        StartOutcome outcome = await Run(viewModel);

        // Assert
        outcome.ShouldBe(StartOutcome.HandOver(
            "Tym razem program nie szukał aktualizacji, bo ostatnie pobieranie się nie udało. Działa w wersji 0.2.0 i spróbuje ponownie przy następnym uruchomieniu."));
    }

    [Fact]
    public async Task RunAsync_ACopyOutsideTheInstallFolder_HandsOverWithWhyInPolishAndNoReport()
    {
        // Arrange
        StartWindowViewModel viewModel = ViewModelBuilder.StartWindow(
            ViewModelBuilder.CheckAnswering(AppUpdateCheckResponse.NotTheInstalledCopy()));

        // Act
        StartOutcome outcome = await Run(viewModel);

        // Assert
        outcome.ShouldBe(StartOutcome.HandOver(
            "Ta kopia programu nie aktualizuje się sama, bo nie działa z folderu instalacji. Zainstalowany program aktualizuje się sam: uruchom go ze skrótu „LOTRO po Polsku” w menu Start lub na pulpicie. Ta kopia działa w wersji 0.2.0."));
    }

    [Theory]
    [InlineData("0.3.0", "The installer could not install version 0.3.0 and started the app again.")]
    [InlineData(null, "The installer could not install version unknown and started the app again.")]
    public async Task RunAsync_AnUpdateSkippedAfterAFailedInstall_OffersAReportWithTheInstallersLog(string? failedVersion, string message)
    {
        // Arrange: the installer that failed started the app, and its record names the version, unless it could not be read.
        StartWindowViewModel viewModel = ViewModelBuilder.StartWindow(
            ViewModelBuilder.CheckAnswering(AppUpdateCheckResponse.Skipped(AppUpdateRecordKind.InstallStarted, failedVersion)));

        // Act
        StartOutcome outcome = await Run(viewModel);

        // Assert
        outcome.ShouldBe(StartOutcome.HandOver(
            "Aktualizacja się nie udała. Częstą przyczyną jest program antywirusowy: sprawdź, czy nie blokuje „LOTRO po Polsku”. Program działa w wersji 0.2.0 i spróbuje ponownie przy następnym uruchomieniu.",
            new ErrorReportFailure("update the app", "AppUpdate.InstallerFailedBefore", message),
            ErrorReportLog.Installer));
    }

    [Fact]
    public async Task RunAsync_WhileTheCheckRuns_IsInTheCheckingPhase()
    {
        // Arrange
        TaskCompletionSource<Result<AppUpdateCheckResponse>> check = new(TaskCreationOptions.RunContinuationsAsynchronously);
        StartWindowViewModel viewModel = ViewModelBuilder.StartWindow(ViewModelBuilder.CheckAnsweringWhen(check.Task));

        (StartPhase During, StartPhase After) phases = await _fixture.Session.Dispatch(
            async () =>
            {
                // Act
                Task<StartOutcome> run = viewModel.RunAsync(false);
                await Task.Delay(TimeSpan.FromMilliseconds(50));
                StartPhase during = viewModel.Phase;
                check.SetResult(Result.Success(AppUpdateCheckResponse.UpToDate()));
                await run;
                return (during, viewModel.Phase);
            },
            CancellationToken.None);

        // Assert
        phases.During.ShouldBe(StartPhase.Checking);
        phases.After.ShouldBe(StartPhase.Finished);
    }

    [Fact]
    public async Task RunAsync_WhileTheDownloadRuns_SaysWhichVersionInPolish()
    {
        // Arrange
        TaskCompletionSource<Result> install = new(TaskCreationOptions.RunContinuationsAsynchronously);
        StartWindowViewModel viewModel = ViewModelBuilder.StartWindow(
            ViewModelBuilder.CheckAnswering(AppUpdateCheckResponse.UpdateAvailable(Update)),
            ViewModelBuilder.InstallAnsweringWhen(install.Task, AppUpdateStage.Downloading));

        (StartPhase Phase, string Status) during = await _fixture.Session.Dispatch(
            async () =>
            {
                // Act
                Task<StartOutcome> run = viewModel.RunAsync(false);
                await WaitUntil(() => viewModel.Phase == StartPhase.Downloading);
                (StartPhase, string) snapshot = (viewModel.Phase, viewModel.StatusText);
                install.SetResult(Result.Failure(DomainErrors.AppUpdate.TimedOut));
                await run;
                return snapshot;
            },
            CancellationToken.None);

        // Assert
        during.Phase.ShouldBe(StartPhase.Downloading);
        during.Status.ShouldBe("Pobieram wersję 0.3.0…");
    }

    [Fact]
    public async Task RunAsync_WhileTheInstallerStarts_SaysSoInPolish()
    {
        // Arrange
        TaskCompletionSource<Result> install = new(TaskCreationOptions.RunContinuationsAsynchronously);
        StartWindowViewModel viewModel = ViewModelBuilder.StartWindow(
            ViewModelBuilder.CheckAnswering(AppUpdateCheckResponse.UpdateAvailable(Update)),
            ViewModelBuilder.InstallAnsweringWhen(install.Task, AppUpdateStage.Downloading, AppUpdateStage.StartingInstaller));

        (StartPhase Phase, string Status) during = await _fixture.Session.Dispatch(
            async () =>
            {
                // Act
                Task<StartOutcome> run = viewModel.RunAsync(false);
                await WaitUntil(() => viewModel.Phase == StartPhase.StartingInstaller);
                (StartPhase, string) snapshot = (viewModel.Phase, viewModel.StatusText);
                install.SetResult(Result.Failure(DomainErrors.AppUpdate.InstallerStartFailed("no")));
                await run;
                return snapshot;
            },
            CancellationToken.None);

        // Assert
        during.Phase.ShouldBe(StartPhase.StartingInstaller);
        during.Status.ShouldBe("Uruchamiam instalator…");
    }

    [Fact]
    public async Task RunAsync_WhileTheInstallerRuns_SaysTheAppStartsAgainOnItsOwn()
    {
        // Arrange
        TaskCompletionSource<Result> install = new(TaskCreationOptions.RunContinuationsAsynchronously);
        StartWindowViewModel viewModel = ViewModelBuilder.StartWindow(
            ViewModelBuilder.CheckAnswering(AppUpdateCheckResponse.UpdateAvailable(Update)),
            ViewModelBuilder.InstallAnsweringWhen(
                install.Task, AppUpdateStage.Downloading, AppUpdateStage.StartingInstaller, AppUpdateStage.WaitingForInstaller));

        (StartPhase Phase, string Status) during = await _fixture.Session.Dispatch(
            async () =>
            {
                // Act
                Task<StartOutcome> run = viewModel.RunAsync(false);
                await WaitUntil(() => viewModel.Phase == StartPhase.WaitingForInstaller);
                (StartPhase, string) snapshot = (viewModel.Phase, viewModel.StatusText);
                install.SetResult(Result.Failure(DomainErrors.AppUpdate.InstallerFailed(5)));
                await run;
                return snapshot;
            },
            CancellationToken.None);

        // Assert
        during.Phase.ShouldBe(StartPhase.WaitingForInstaller);
        during.Status.ShouldBe("Instaluję wersję 0.3.0. Program sam uruchomi się ponownie.");
    }

    [Fact]
    public async Task RunAsync_AFailedDownload_LeavesTheSharedBarEmptyForTheMainWindow()
    {
        // Arrange
        ProgressBarViewModel progress = new();
        ICommandHandler<InstallAppUpdateCommand, Result> install = Substitute.For<ICommandHandler<InstallAppUpdateCommand, Result>>();
        install.Handle(Arg.Any<InstallAppUpdateCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                progress.Report(new OperationProgress(60, 100));
                return new ValueTask<Result>(Result.Failure(DomainErrors.AppUpdate.TimedOut));
            });
        StartWindowViewModel viewModel = ViewModelBuilder.StartWindow(
            ViewModelBuilder.CheckAnswering(AppUpdateCheckResponse.UpdateAvailable(Update)), install, progress: progress);

        (int Percent, bool Indeterminate) bar = await _fixture.Session.Dispatch(
            async () =>
            {
                // Act
                await viewModel.RunAsync(false);
                await Task.Delay(TimeSpan.FromMilliseconds(50));
                return (progress.Percent, progress.IsIndeterminate);
            },
            CancellationToken.None);

        // Assert
        bar.Percent.ShouldBe(0);
        bar.Indeterminate.ShouldBeFalse();
    }

    public StartWindowViewModelTests(HeadlessSessionFixture fixture)
    {
        _fixture = fixture;
    }

    private Task<StartOutcome> Run(StartWindowViewModel viewModel, bool startedAfterFailedInstall = false) =>
        _fixture.Session.Dispatch(() => viewModel.RunAsync(startedAfterFailedInstall), CancellationToken.None);

    /// <summary>Awaiting on the UI thread lets the stage reports, which are posts, land.</summary>
    private static async Task WaitUntil(Func<bool> condition)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            await Task.Delay(TimeSpan.FromMilliseconds(10), timeout.Token);
        }
    }
}
