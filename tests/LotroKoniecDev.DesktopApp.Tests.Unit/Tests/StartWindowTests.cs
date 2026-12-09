using System.Reflection;
using Avalonia.Controls;
using LotroKoniecDev.Application.Features.AppUpdating;
using LotroKoniecDev.DesktopApp.Presentation.Start;
using LotroKoniecDev.DesktopApp.Tests.Unit.Shared;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Tests;

/// <summary>
/// The start window (spec 0016, #1679): its look, and what it does with the player's close in each
/// phase of the update (owner decision of 2026-12-08 on #1679).
/// </summary>
/// <remarks>
/// Every window closes in a <c>finally</c>: the session is shared, so a failed check must not leave a
/// window open for the next test.
/// </remarks>
[Collection(HeadlessSessionCollection.Name)]
public sealed class StartWindowTests
{
    private static readonly AvailableAppUpdate Update = new(
        new DesktopVersion(0, 3, 0),
        new Uri("https://github.com/koniecdev/LotroKoniecDev/releases/download/desktop-v0.3.0/LotroPoPolsku-Setup-0.3.0.exe"),
        new Uri("https://github.com/koniecdev/LotroKoniecDev/releases/download/desktop-v0.3.0/LotroPoPolsku-Setup-0.3.0.exe.sha256"));

    /// <summary>
    /// What Windows' close message (Alt+F4, the taskbar's close) calls: the platform hands it to this
    /// private handler with <see cref="WindowCloseReason.WindowClosing"/>, as a close that is not the
    /// app's own. The headless platform has no such message, so the test calls the handler.
    /// </summary>
    private static readonly MethodInfo? PlatformCloseHandler =
        typeof(Window).GetMethod("HandleClosing", BindingFlags.Instance | BindingFlags.NonPublic, [typeof(WindowCloseReason)]);

    private readonly HeadlessSessionFixture _fixture;

    [Fact]
    public async Task Show_AStartWindow_HasNoTitleBarAnOwnTitleAndTheStatusInPolish()
    {
        (WindowDecorations Decorations, bool InTaskbar, string? Title, string? Status, bool HasBar) window =
            await _fixture.Session.Dispatch(
                () =>
                {
                    StartWindow start = new() { DataContext = ViewModelBuilder.StartWindow(ViewModelBuilder.DevelopmentBuildCheck()) };
                    start.Show();
                    try
                    {
                        return Task.FromResult((
                            start.WindowDecorations,
                            start.ShowInTaskbar,
                            start.Title,
                            start.FindControl<TextBlock>("StartStatusText")?.Text,
                            start.FindControl<ProgressBar>("StartProgressBar") is not null));
                    }
                    finally
                    {
                        start.Close();
                    }
                },
                CancellationToken.None);

        // In the taskbar, so a long download can be found, and with a title the main window does not share.
        window.Decorations.ShouldBe(WindowDecorations.None);
        window.InTaskbar.ShouldBeTrue();
        window.Title.ShouldBe("LOTRO po Polsku – aktualizacja");
        window.Status.ShouldBe("Sprawdzam, czy jest nowa wersja…");
        window.HasBar.ShouldBeTrue();
    }

    [Theory]
    [InlineData(StartPhase.Checking, false)]
    [InlineData(StartPhase.Downloading, false)]
    [InlineData(StartPhase.StartingInstaller, false)]
    [InlineData(StartPhase.WaitingForInstaller, true)]
    public async Task PlayersClose_InEachPhaseOfTheUpdate_ClosesTheWindowOnlyWhileTheInstallerRuns(StartPhase phase, bool closes)
    {
        // Arrange
        PlatformCloseHandler.ShouldNotBeNull("Avalonia renamed the handler of the platform's close; find its new name.");
        TaskCompletionSource<Result<AppUpdateCheckResponse>> check = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<Result> install = new(TaskCreationOptions.RunContinuationsAsynchronously);
        StartWindowViewModel viewModel = ViewModelBuilder.StartWindow(
            ViewModelBuilder.CheckAnsweringWhen(check.Task),
            ViewModelBuilder.InstallAnsweringWhen(install.Task, StagesUpTo(phase)));

        (bool Closed, StartPhase PhaseAtClose) state = await _fixture.Session.Dispatch(
            async () =>
            {
                StartWindow start = new() { DataContext = viewModel };
                start.Show();
                bool closed = false;
                start.Closed += (_, _) => closed = true;
                Task<StartOutcome> run = viewModel.RunAsync(false);
                try
                {
                    if (phase != StartPhase.Checking)
                    {
                        check.SetResult(Result.Success(AppUpdateCheckResponse.UpdateAvailable(Update)));
                    }

                    await WaitUntil(() => viewModel.Phase == phase);

                    // Act
                    PlatformCloseHandler.Invoke(start, [WindowCloseReason.WindowClosing]);
                    await Task.Delay(TimeSpan.FromMilliseconds(20));
                    return (closed, viewModel.Phase);
                }
                finally
                {
                    check.TrySetResult(Result.Success(AppUpdateCheckResponse.UpToDate()));
                    install.TrySetResult(Result.Failure(DomainErrors.AppUpdate.InstallerFailed(5)));
                    await run;
                    start.Close();
                }
            },
            CancellationToken.None);

        // Assert: a stuck installer never traps the player, and no close skips the update.
        state.PhaseAtClose.ShouldBe(phase);
        state.Closed.ShouldBe(closes);
    }

    public StartWindowTests(HeadlessSessionFixture fixture)
    {
        _fixture = fixture;
    }

    private static AppUpdateStage[] StagesUpTo(StartPhase phase) => phase switch
    {
        StartPhase.StartingInstaller => [AppUpdateStage.Downloading, AppUpdateStage.StartingInstaller],
        StartPhase.WaitingForInstaller =>
            [AppUpdateStage.Downloading, AppUpdateStage.StartingInstaller, AppUpdateStage.WaitingForInstaller],
        _ => [AppUpdateStage.Downloading]
    };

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
