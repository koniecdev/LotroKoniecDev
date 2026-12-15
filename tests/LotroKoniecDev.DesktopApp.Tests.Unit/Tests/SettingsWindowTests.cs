using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation.ViewModels;
using LotroKoniecDev.DesktopApp.Presentation.Views;
using LotroKoniecDev.DesktopApp.Tests.Unit.Shared;
using LotroKoniecDev.Domain.Core.Monads;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Tests;

/// <remarks>Every window closes in a <c>finally</c>: the session is shared.</remarks>
[Collection(HeadlessSessionCollection.Name)]
public sealed class SettingsWindowTests
{
    private readonly HeadlessSessionFixture _fixture;

    [Fact]
    public async Task Show_WithTheSettingsInUse_FillsEveryFieldUnderPolishLabels()
    {
        (string? Title, List<string?> Labels, string? GameFolder, object? Save, object? Cancel) shown =
            await _fixture.Session.Dispatch(
                () =>
                {
                    SettingsWindow window = ShowWith(Editing(ViewModelBuilder.WithASavedGame()));
                    try
                    {
                        return (
                            window.Title,
                            window.GetLogicalDescendants().OfType<TextBlock>().Select(text => text.Text).ToList(),
                            window.FindControl<TextBox>("GameFolderBox")?.Text,
                            window.FindControl<Button>("SaveSettingsButton")?.Content,
                            window.FindControl<Button>("CancelSettingsButton")?.Content);
                    }
                    finally
                    {
                        window.Close();
                    }
                },
                CancellationToken.None);

        shown.Title.ShouldBe("Ustawienia");
        shown.Labels.ShouldContain("Folder gry");
        shown.Labels.ShouldContain("Własny plik polish.txt (opcjonalnie)");
        shown.GameFolder.ShouldBe(ViewModelBuilder.SavedGameFolder);
        shown.Save.ShouldBe("Zapisz");
        shown.Cancel.ShouldBe("Anuluj");
    }

    [Fact]
    public async Task Show_WithTheSettingsInUse_HasNoCheckBoxBesideTheConsents()
    {
        (bool NamedFound, string?[] CheckBoxes) shown = await _fixture.Session.Dispatch(
            () =>
            {
                SettingsWindow window = ShowWith(Editing(ViewModelBuilder.WithASavedGame()));
                try
                {
                    return (
                        window.FindControl<CheckBox>("AutoPatchBox") is not null,
                        window.GetLogicalDescendants().OfType<CheckBox>().Select(box => box.Name).ToArray());
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        // „Spolszczenie” is a ToggleSwitch (spec 0022), so the only boxes are the two consents (spec 0021).
        shown.NamedFound.ShouldBeFalse();
        shown.CheckBoxes.ShouldBe(["SettingsCrashReportsBox", "SettingsUsageStatisticsBox"]);
    }

    [Fact]
    public async Task Show_WithTheSettingsInUse_ShowsTheSwitchAndTheRepairButton()
    {
        (bool? SwitchOn, object? Button, bool ButtonVisible, bool ButtonEnabled, bool WithdrawalVisible) shown = await _fixture.Session.Dispatch(
            () =>
            {
                SettingsWindow window = ShowWith(Editing(ViewModelBuilder.WithASavedGame()));
                try
                {
                    Button button = window.FindControl<Button>("RepairTextsButton")!;
                    return (
                        window.FindControl<ToggleSwitch>("TranslationEnabledSwitch")!.IsChecked,
                        button.Content,
                        button.IsVisible,
                        button.IsEnabled,
                        window.FindControl<Button>("WithdrawRepairButton")!.IsVisible);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        // Spec 0022: on by default, and „Napraw teksty” works for the saved game.
        shown.SwitchOn.ShouldBe(true);
        shown.Button.ShouldBe("Napraw teksty");
        shown.ButtonVisible.ShouldBeTrue();
        shown.ButtonEnabled.ShouldBeTrue();
        shown.WithdrawalVisible.ShouldBeFalse();
    }

    [Fact]
    public async Task Show_ARepairRequestWaiting_ShowsItsWithdrawalInsteadOfTheRepairButton()
    {
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        builder.CleanStartFiles.ReadMarks(Arg.Any<DesktopPatchFiles>()).Returns(new CleanStartMarks(IsRequested: true, IsClean: false));

        (bool RepairVisible, object? Withdrawal, bool WithdrawalVisible, bool WithdrawalEnabled) shown = await _fixture.Session.Dispatch(
            () =>
            {
                SettingsWindow window = ShowWith(Editing(builder));
                try
                {
                    Button withdrawal = window.FindControl<Button>("WithdrawRepairButton")!;
                    return (
                        window.FindControl<Button>("RepairTextsButton")!.IsVisible,
                        withdrawal.Content,
                        withdrawal.IsVisible,
                        withdrawal.IsEnabled);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        // Spec 0022: one button in one place, so the window does not grow.
        shown.RepairVisible.ShouldBeFalse();
        shown.Withdrawal.ShouldBe("Anuluj naprawę tekstów");
        shown.WithdrawalVisible.ShouldBeTrue();
        shown.WithdrawalEnabled.ShouldBeTrue();
    }

    [Fact]
    public async Task ToggleTheSwitchOff_InTheWindow_HidesTheRepairButton()
    {
        bool visible = await _fixture.Session.Dispatch(
            () =>
            {
                SettingsWindow window = ShowWith(Editing(ViewModelBuilder.WithASavedGame()));
                try
                {
                    window.FindControl<ToggleSwitch>("TranslationEnabledSwitch")!.IsChecked = false;
                    Dispatcher.UIThread.RunJobs();
                    return window.FindControl<Button>("RepairTextsButton")!.IsEffectivelyVisible;
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        visible.ShouldBeFalse();
    }

    [Fact]
    public async Task Show_Always_OffersNoFieldForTheServerAddress()
    {
        // The address is built in, so nothing in the window may send the app to another server (#1481).
        (List<string?> TextBoxes, List<string?> Labels) shown = await _fixture.Session.Dispatch(
            () =>
            {
                SettingsWindow window = ShowWith(Editing(ViewModelBuilder.WithASavedGame()));
                try
                {
                    return (
                        window.GetLogicalDescendants().OfType<TextBox>().Select(box => box.Name).ToList(),
                        window.GetLogicalDescendants().OfType<TextBlock>().Select(text => text.Text).ToList());
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        shown.TextBoxes.ShouldBe(["GameFolderBox", "TranslationFileBox"]);
        shown.Labels
            .Where(text =>
                text is not null
                && (text.Contains("serwer", StringComparison.OrdinalIgnoreCase) || text.Contains("adres", StringComparison.OrdinalIgnoreCase)))
            .ShouldBeEmpty();
    }

    [Fact]
    public async Task ClickZapisz_WithValidValues_ClosesTheWindow()
    {
        bool stillOpen = await _fixture.Session.Dispatch(
            () =>
            {
                SettingsWindow window = ShowWith(Editing(ViewModelBuilder.WithASavedGame()));
                try
                {
                    Click(window, "SaveSettingsButton");
                    return window.IsVisible;
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        stillOpen.ShouldBeFalse();
    }

    [Fact]
    public async Task ClickZapisz_WithAFolderWithoutTheGame_ShowsWhyAndStaysOpen()
    {
        string emptyFolder = ViewModelBuilder.Rooted("Puste");
        (bool StillOpen, bool? ErrorVisible, string? Error) state = await _fixture.Session.Dispatch(
            () =>
            {
                SettingsViewModel viewModel = Editing(ViewModelBuilder.WithASavedGame());
                viewModel.GameFolder = emptyFolder;
                SettingsWindow window = ShowWith(viewModel);
                try
                {
                    Click(window, "SaveSettingsButton");
                    TextBlock? error = window.FindControl<TextBlock>("SettingsErrorText");
                    return (window.IsVisible, error?.IsVisible, error?.Text);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        state.StillOpen.ShouldBeTrue();
        state.ErrorVisible.ShouldBe(true);
        state.Error.ShouldNotBeNull().ShouldStartWith($"W folderze {emptyFolder} nie ma pliku");
    }

    [Fact]
    public async Task ClickZapisz_TheFileCannotBeWritten_OffersAReportInTheWindow()
    {
        // Arrange
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        SettingsViewModel viewModel = Editing(builder);
        builder.SettingsFile.WriteFailure = new IOException("disk full");

        // Act
        (bool Before, bool After, int Sent) state = await _fixture.Session.Dispatch(
            async () =>
            {
                SettingsWindow window = ShowWith(viewModel);
                try
                {
                    bool before = IsOnScreen(window, "SendErrorReportButton");
                    Click(window, "SaveSettingsButton");
                    bool after = IsOnScreen(window, "SendErrorReportButton");
                    await viewModel.Report.SendAsync();
                    return (before, after, builder.SentReports.Count);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        // Assert
        state.Before.ShouldBeFalse();
        state.After.ShouldBeTrue();
        state.Sent.ShouldBe(1);
    }

    [Fact]
    public async Task Close_ByThePlayerWhileItsReportIsOnItsWay_WaitsForTheAnswer()
    {
        // Arrange: no other window shows this report, so a close now would lose its number.
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        TaskCompletionSource<Result> answer = AnsweringLater(builder);
        SettingsViewModel viewModel = Editing(builder);
        builder.SettingsFile.WriteFailure = new IOException("disk full");

        // Act
        (bool[] ButtonsMeanwhile, bool OpenAfterClose, bool[] ButtonsLater) state = await _fixture.Session.Dispatch(
            async () =>
            {
                SettingsWindow window = ShowWith(viewModel);
                try
                {
                    Click(window, "SaveSettingsButton");
                    Task send = viewModel.Report.SendAsync();
                    bool[] meanwhile = SaveAndCancelEnabled(window);
                    PlayersClose.Request(window);
                    bool open = window.IsVisible;
                    answer.SetResult(Result.Success());
                    await send;
                    return (meanwhile, open, SaveAndCancelEnabled(window));
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        // Assert
        state.ButtonsMeanwhile.ShouldBe([false, false]);
        state.OpenAfterClose.ShouldBeTrue();
        state.ButtonsLater.ShouldBe([true, true]);
    }

    [Theory]
    [InlineData(WindowCloseReason.OSShutdown)]
    [InlineData(WindowCloseReason.ApplicationShutdown)]
    [InlineData(WindowCloseReason.OwnerWindowClosing)]
    public async Task Close_ByWindowsOrTheAppWhileItsReportIsOnItsWay_NeverWaits(WindowCloseReason reason)
    {
        // Arrange
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        TaskCompletionSource<Result> answer = AnsweringLater(builder);
        SettingsViewModel viewModel = Editing(builder);
        builder.SettingsFile.WriteFailure = new IOException("disk full");

        // Act
        bool closed = await _fixture.Session.Dispatch(
            () =>
            {
                SettingsWindow window = ShowWith(viewModel);
                bool isClosed = false;
                window.Closed += (_, _) => isClosed = true;
                try
                {
                    Click(window, "SaveSettingsButton");
                    viewModel.Report.SendCommand.Execute(null);
                    PlayersClose.Request(window, reason);
                    return isClosed;
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);
        answer.SetResult(Result.Success());

        // Assert
        closed.ShouldBeTrue();
    }

    [Fact]
    public async Task ClickZapisz_AReportOnAShortScreen_KeepsTheWindowInsideTheWorkArea()
    {
        // Arrange: the report makes this window much taller. The work area holds the window before the report, not after.
        PixelRect workArea = new(0, 0, 1280, 660);
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        SettingsViewModel viewModel = Editing(builder);
        builder.SettingsFile.WriteFailure = new IOException("disk full");

        // Act
        (double Before, double Height, double Bottom) shown = await _fixture.Session.Dispatch(
            () =>
            {
                SettingsWindow window = new() { DataContext = viewModel, WorkAreaSource = () => workArea };
                window.Show();
                Dispatcher.UIThread.RunJobs();
                try
                {
                    double before = window.ClientSize.Height;
                    window.Position = new PixelPoint(0, workArea.Bottom - (int)before);
                    Click(window, "SaveSettingsButton");
                    return (before, window.ClientSize.Height, window.Position.Y + window.ClientSize.Height);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        // Assert
        shown.Height.ShouldBeGreaterThan(shown.Before);
        shown.Height.ShouldBeLessThanOrEqualTo(workArea.Height);
        shown.Bottom.ShouldBeLessThanOrEqualTo(workArea.Bottom);
    }

    [Fact]
    public async Task ClickPrivacyPolicy_UnderTheConsents_OpensTheDesktopAppSection()
    {
        // Arrange
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();

        // Act
        await _fixture.Session.Dispatch(
            () =>
            {
                SettingsWindow window = ShowWith(Editing(builder));
                try
                {
                    Click(window, "SettingsPrivacyPolicyButton");
                    return true;
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        // Assert
        builder.Explorer.Received(1).Open("https://auth.lotro-translator.pl/Account/PrivacyPolicy#desktop-app");
    }

    [Theory]
    [InlineData("Wysyłaj raporty o błędach automatycznie", true, false)]
    [InlineData("Wysyłaj statystyki użycia", false, true)]
    public async Task Tick_TheConsentBoxThePlayerReads_TurnsOnOnlyItsOwnPurpose(string label, bool crashReports, bool usageStatistics)
    {
        // Arrange
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        builder.ConsentFile.Contents = ViewModelBuilder.ConsentJson(crashReports: false, usageStatistics: false);

        // Act
        await _fixture.Session.Dispatch(
            () =>
            {
                SettingsWindow window = ShowWith(Editing(builder));
                try
                {
                    // Found by the text the player reads, never by its name.
                    ConsentQuestionTests.BoxLabelled(window, label).IsChecked = true;
                    Dispatcher.UIThread.RunJobs();
                    return true;
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        // Assert
        builder.Consent.AllowsCrashReports.ShouldBe(crashReports);
        builder.Consent.AllowsUsageStatistics.ShouldBe(usageStatistics);
    }

    [Fact]
    public async Task ClickAnuluj_Always_ClosesTheWindow()
    {
        bool stillOpen = await _fixture.Session.Dispatch(
            () =>
            {
                SettingsWindow window = ShowWith(Editing(ViewModelBuilder.WithASavedGame()));
                try
                {
                    Click(window, "CancelSettingsButton");
                    return window.IsVisible;
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        stillOpen.ShouldBeFalse();
    }

    public SettingsWindowTests(HeadlessSessionFixture fixture)
    {
        _fixture = fixture;
    }

    /// <summary>The settings as the main window hands them over: loaded, then copied into the fields.</summary>
    private static SettingsViewModel Editing(ViewModelBuilder builder)
    {
        builder.Store.Load();
        SettingsViewModel viewModel = builder.Settings();
        viewModel.BeginEdit();
        return viewModel;
    }

    private static SettingsWindow ShowWith(SettingsViewModel viewModel)
    {
        SettingsWindow window = new() { DataContext = viewModel };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static TaskCompletionSource<Result> AnsweringLater(ViewModelBuilder builder)
    {
        TaskCompletionSource<Result> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        builder.SendReportHandler.Handle(Arg.Any<SendErrorReportCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ValueTask<Result>(answer.Task));
        return answer;
    }

    private static bool[] SaveAndCancelEnabled(Window window) =>
    [
        window.FindControl<Button>("SaveSettingsButton")!.IsEffectivelyEnabled,
        window.FindControl<Button>("CancelSettingsButton")!.IsEffectivelyEnabled
    ];

    private static bool IsOnScreen(Window window, string buttonName) =>
        window.GetVisualDescendants().OfType<Button>().Any(button => button.Name == buttonName && button.IsEffectivelyVisible);

    /// <summary>A missing button or command throws here, which fails the test.</summary>
    private static void Click(Window window, string buttonName)
    {
        Button button = window.FindControl<Button>(buttonName)!;
        button.Command!.Execute(button.CommandParameter);
        Dispatcher.UIThread.RunJobs();
    }
}
