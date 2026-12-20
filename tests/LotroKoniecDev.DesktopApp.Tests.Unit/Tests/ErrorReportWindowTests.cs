using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation.ViewModels;
using LotroKoniecDev.DesktopApp.Presentation.Views;
using LotroKoniecDev.DesktopApp.Tests.Unit.Shared;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Tests;

/// <summary>The report's control and window, drawn from the real XAML (spec 0020).</summary>
[Collection(HeadlessSessionCollection.Name)]
public sealed class ErrorReportWindowTests
{
    private static readonly ErrorReportFailure Failure = new("launch", "GameLaunch.LaunchFailed", "the launcher did not start");

    /// <summary>1366 x 768 at 100 % with a taskbar: the window is taller than that after a failed send.</summary>
    private static readonly PixelRect LaptopWorkArea = new(0, 0, 1366, 720);

    private readonly HeadlessSessionFixture _fixture;

    [Fact]
    public async Task Panel_NothingToReport_IsNotInTheMainWindow()
    {
        bool[] visible = await _fixture.Session.Dispatch(
            () => WithWindow(
                new MainWindow { DataContext = ViewModelBuilder.WithASavedGame().MainWindow() },
                window => Panels(window).Select(panel => panel.IsEffectivelyVisible).ToArray()),
            CancellationToken.None);

        // The fourth is the automatic crash report's (spec 0021).
        visible.ShouldBe([false, false, false, false]);
    }

    [Fact]
    public async Task CrashReportPanel_NoAutomaticReport_HidesTheHeadingAboutALastCrash()
    {
        // Act
        (bool Panel, bool Heading) shown = await _fixture.Session.Dispatch(
            () => WithWindow(
                new MainWindow { DataContext = ViewModelBuilder.WithASavedGame().MainWindow() },
                window => (
                    window.FindControl<StackPanel>("CrashReportPanel")!.IsEffectivelyVisible,
                    window.FindControl<TextBlock>("LastRunCrashedText")!.IsEffectivelyVisible)),
            CancellationToken.None);

        // Assert: "Ostatnio aplikacja zamknęła się z błędem." shows only with a report about it (spec 0021).
        shown.Panel.ShouldBeFalse();
        shown.Heading.ShouldBeFalse();
    }

    [Fact]
    public async Task Panel_AnErrorInThePlayRun_ShowsTheNoteTheLinkAndTheTwoButtonsNextToItsStatus()
    {
        // Arrange
        MainWindowViewModel viewModel = ViewModelBuilder.WithASavedGame().MainWindow();

        // Act
        (string[] Visible, string?[] Texts, bool[] Panels) state = await _fixture.Session.Dispatch(
            () => WithWindow(
                new MainWindow { DataContext = viewModel },
                window =>
                {
                    viewModel.PatchAndPlay.Report.Offer(Failure);
                    window.UpdateLayout();
                    ErrorReportPanel panel = window.FindControl<ErrorReportPanel>("PlayReport").ShouldNotBeNull();
                    return (
                        VisibleButtons(panel),
                        panel.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text).ToArray(),
                        Panels(window).Select(each => each.IsEffectivelyVisible).ToArray());
                }),
            CancellationToken.None);

        // Assert
        state.Visible.ShouldBe(["PrivacyPolicyButton", "SendErrorReportButton", "PreviewErrorReportButton"]);
        state.Texts.ShouldContain(
            "Raport trafi do Sentry, usługi, w której zbieramy błędy. Zawiera opis błędu, wersję programu i systemu Windows " +
            "oraz ostatnie 200 wierszy logu.");
        state.Texts.ShouldContain("Polityka prywatności");
        state.Texts.ShouldContain("Wyślij raport");
        state.Texts.ShouldContain("Pokaż, co wyślemy (możesz dodać komentarz)");
        state.Panels.Count(visible => visible).ShouldBe(1);
    }

    [Fact]
    public async Task Panel_ClickOnThePreviewButton_OpensTheWindowOverTheOwnerAndSendsNothing()
    {
        // Arrange
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        MainWindowViewModel viewModel = builder.MainWindow();

        // Act
        (object? DataContext, string? Event, string? Log) preview = await _fixture.Session.Dispatch(
            () => WithWindow(
                new MainWindow { DataContext = viewModel },
                window =>
                {
                    viewModel.PatchAndPlay.Report.Offer(Failure);
                    window.UpdateLayout();
                    Click(window.FindControl<ErrorReportPanel>("PlayReport").ShouldNotBeNull(), "PreviewErrorReportButton");
                    ErrorReportWindow opened = window.OwnedWindows.ShouldHaveSingleItem().ShouldBeOfType<ErrorReportWindow>();
                    try
                    {
                        return (
                            opened.DataContext,
                            opened.FindControl<TextBox>("EventPreviewBox")?.Text,
                            opened.FindControl<TextBox>("LogPreviewBox")?.Text);
                    }
                    finally
                    {
                        opened.Close();
                    }
                }),
            CancellationToken.None);

        // Assert
        ErrorReportViewModel report = viewModel.PatchAndPlay.Report;
        preview.DataContext.ShouldBeSameAs(report);
        preview.Event.ShouldBe(report.EventText);
        preview.Log.ShouldBe(report.LogText);
        builder.SendReportHandler.ReceivedCalls().ShouldBeEmpty();
    }

    [Theory]
    [InlineData("PlayReport")]
    [InlineData("GameFolderReport")]
    [InlineData("UpdateReport")]
    public async Task Panel_AnErrorInOnePlace_ShowsOnlyTheControlOfThatPlace(string panelName)
    {
        // Arrange
        MainWindowViewModel viewModel = ViewModelBuilder.WithASavedGame().MainWindow();
        Dictionary<string, ErrorReportViewModel> reports = new()
        {
            ["PlayReport"] = viewModel.PatchAndPlay.Report,
            ["GameFolderReport"] = viewModel.GameFolder.Report,
            ["UpdateReport"] = viewModel.UpdateReport
        };

        // Act
        string?[] visible = await _fixture.Session.Dispatch(
            () => WithWindow(
                new MainWindow { DataContext = viewModel },
                window =>
                {
                    reports[panelName].Offer(Failure);
                    window.UpdateLayout();
                    return Panels(window).Where(panel => panel.IsEffectivelyVisible).Select(panel => panel.Name).ToArray();
                }),
            CancellationToken.None);

        // Assert
        visible.ShouldBe([panelName]);
    }

    [Fact]
    public async Task Panel_AClickOnSend_ShowsTheWaitAndThenTheNumberInPlaceOfTheButtons()
    {
        // Arrange
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        TaskCompletionSource<Result> answer = AnsweringLater(builder);
        ErrorReportViewModel report = builder.ErrorReport();

        // Act: one control from the error to the answer, as the player sees it.
        (string? Waiting, string[] ButtonsMeanwhile, bool SendEnabled, string? Sent, string[] ButtonsAfter) state = await _fixture.Session.Dispatch(
            () => WithPanelAsync(
                report,
                async panel =>
                {
                    report.Offer(Failure);
                    panel.UpdateLayout();
                    Press(panel, "SendErrorReportButton");
                    panel.UpdateLayout();
                    string? waiting = VisibleText(panel, "ErrorReportStatusText");
                    string[] meanwhile = VisibleButtons(panel);
                    bool sendEnabled = ButtonNamed(panel, "SendErrorReportButton").IsEffectivelyEnabled;
                    answer.SetResult(Result.Success());
                    await WaitUntil(() => report.State == ErrorReportState.Sent);
                    panel.UpdateLayout();
                    return (waiting, meanwhile, sendEnabled, VisibleText(panel, "SentErrorReportText"), VisibleButtons(panel));
                }),
            CancellationToken.None);

        // Assert
        state.Waiting.ShouldBe("Wysyłam raport…");
        state.ButtonsMeanwhile.ShouldBe(["PrivacyPolicyButton", "SendErrorReportButton", "PreviewErrorReportButton"]);
        state.SendEnabled.ShouldBeFalse();
        state.Sent.ShouldNotBeNull().ShouldContain(builder.SentReports.ShouldHaveSingleItem().ReportNumber);
        state.ButtonsAfter.ShouldBeEmpty();
    }

    [Fact]
    public async Task Panel_AnErrorWhoseLogCannotBeRead_DoesNotPromiseTheLog()
    {
        // Arrange
        ViewModelBuilder builder = new();
        builder.LogReader.ReadTail(Arg.Any<long>()).Returns(string.Empty);
        ErrorReportViewModel report = builder.ErrorReport();

        // Act
        string? note = await _fixture.Session.Dispatch(
            () => WithPanelAsync(
                report,
                panel =>
                {
                    report.Offer(Failure);
                    panel.UpdateLayout();
                    return Task.FromResult(VisibleText(panel, "ErrorReportNoteText"));
                }),
            CancellationToken.None);

        // Assert
        note.ShouldBe("Raport trafi do Sentry, usługi, w której zbieramy błędy. Zawiera opis błędu oraz wersję programu i systemu Windows.");
    }

    [Fact]
    public async Task Panel_ANewerErrorDuringTheSend_ShowsTheEarlierNumberAboveItsOwnButtons()
    {
        // Arrange
        ViewModelBuilder builder = new();
        TaskCompletionSource<Result> answer = AnsweringLater(builder);
        ErrorReportViewModel report = builder.ErrorReport();

        // Act
        (string? Before, string? Earlier, string[] Buttons) state = await _fixture.Session.Dispatch(
            () => WithPanelAsync(
                report,
                async panel =>
                {
                    report.Offer(Failure);
                    panel.UpdateLayout();
                    string? before = VisibleText(panel, "SentErrorReportText");
                    Press(panel, "SendErrorReportButton");
                    report.Offer(Failure);
                    answer.SetResult(Result.Success());
                    await WaitUntil(() => report.State == ErrorReportState.Ready);
                    panel.UpdateLayout();
                    return (before, VisibleText(panel, "SentErrorReportText"), VisibleButtons(panel));
                }),
            CancellationToken.None);

        // Assert
        state.Before.ShouldBeNull();
        state.Earlier.ShouldNotBeNull().ShouldContain(builder.SentReports.ShouldHaveSingleItem().ReportNumber);
        state.Buttons.ShouldBe(["PrivacyPolicyButton", "SendErrorReportButton", "PreviewErrorReportButton"]);
    }

    [Fact]
    public async Task Panel_AClickOnSendThatFails_ShowsWhyAndTheOtherWaysOut()
    {
        // Arrange
        ViewModelBuilder builder = new();
        Refusing(builder);
        ErrorReportViewModel report = builder.ErrorReport();

        // Act
        (string? Status, string[] Buttons, object? SendText, string? NoticeBefore, string? NoticeAfter) state = await _fixture.Session.Dispatch(
            () => WithPanelAsync(
                report,
                async panel =>
                {
                    report.Offer(Failure);
                    panel.UpdateLayout();
                    Press(panel, "SendErrorReportButton");
                    await WaitUntil(() => report.State == ErrorReportState.Failed);
                    panel.UpdateLayout();
                    string? noticeBefore = VisibleText(panel, "ErrorReportNoticeText");
                    Press(panel, "CopyErrorReportButton");
                    await WaitUntil(() => report.NoticeText is not null);
                    panel.UpdateLayout();
                    return (
                        VisibleText(panel, "ErrorReportStatusText"),
                        VisibleButtons(panel),
                        ButtonNamed(panel, "SendErrorReportButton").Content,
                        noticeBefore,
                        VisibleText(panel, "ErrorReportNoticeText"));
                }),
            CancellationToken.None);

        // Assert
        state.Status.ShouldNotBeNull().ShouldStartWith("Sentry nie przyjmuje teraz więcej raportów.");
        state.Buttons.ShouldBe(
            ["PrivacyPolicyButton", "SendErrorReportButton", "PreviewErrorReportButton", "CopyErrorReportButton", "OpenLogFolderButton"]);
        state.SendText.ShouldBe("Wyślij ponownie");
        state.NoticeBefore.ShouldBeNull();
        state.NoticeAfter.ShouldBe("Raport skopiowany.");
    }

    [Fact]
    public async Task FailureButtonsAndTheLink_AClickOnEach_CopiesTheReportAndOpensTheFolderAndThePolicy()
    {
        // Arrange
        ViewModelBuilder builder = new();
        Refusing(builder);
        ErrorReportViewModel report = builder.ErrorReport();
        report.Offer(Failure);
        await report.SendAsync();

        // Act
        await _fixture.Session.Dispatch(
            async () =>
            {
                ErrorReportWindow window = new() { DataContext = report };
                window.Show();
                try
                {
                    Press(window, "OpenLogFolderButton");
                    Press(window, "PrivacyPolicyButton");
                    Press(window, "CopyErrorReportButton");
                    await WaitUntil(() => report.NoticeText is not null);
                    return true;
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        // Assert
        builder.Explorer.Received(1).Open(ViewModelBuilder.LogFolder);
        builder.Explorer.Received(1).Open("https://auth.lotro-translator.pl/Account/PrivacyPolicy#desktop-app");
        await builder.Clipboard.Received(1).SetTextAsync($"{report.EventText}\n\n{report.LogText}");
    }

    [Fact]
    public async Task Window_TheCrashReportIsOnItsWay_WaitsForTheAnswerWithThePlayersClose()
    {
        // Arrange: no other window shows this report, so a close now would lose its number.
        ViewModelBuilder builder = new();
        TaskCompletionSource<Result> answer = AnsweringLater(builder);
        ErrorReportViewModel report = builder.ErrorReport();
        report.OfferCrash(InMemoryCrashReportStore.Crash());

        // Act
        (object? Text, bool Enabled, bool Question, bool CommentEnabled, bool OpenAfterClose, bool EnabledLater, string? Status) state = await _fixture.Session.Dispatch(
            async () =>
            {
                ErrorReportWindow window = new() { DataContext = report };
                window.Show();
                try
                {
                    Button close = window.FindControl<Button>("CloseErrorReportButton").ShouldNotBeNull();
                    Press(window, "SendErrorReportButton");
                    (object? text, bool enabled) = (close.Content, close.IsEffectivelyEnabled);
                    bool question = window.FindControl<TextBlock>("CrashQuestionText").ShouldNotBeNull().IsEffectivelyVisible;
                    bool commentEnabled = window.FindControl<TextBox>("CommentBox").ShouldNotBeNull().IsEffectivelyEnabled;
                    PlayersClose.Request(window);
                    bool openAfterClose = window.IsVisible;
                    answer.SetResult(Result.Success());
                    await WaitUntil(() => report.State == ErrorReportState.Sent);
                    return (text, enabled, question, commentEnabled, openAfterClose, close.IsEffectivelyEnabled, VisibleText(window, "SentErrorReportText"));
                }
                finally
                {
                    answer.TrySetResult(Result.Success());
                    window.Close();
                }
            },
            CancellationToken.None);

        // Assert
        state.Text.ShouldBe("Zamknij");
        state.Enabled.ShouldBeFalse();
        state.Question.ShouldBeFalse();
        state.CommentEnabled.ShouldBeFalse();
        state.OpenAfterClose.ShouldBeTrue();
        state.EnabledLater.ShouldBeTrue();
        state.Status.ShouldNotBeNull().ShouldContain(builder.SentReports.ShouldHaveSingleItem().ReportNumber);
    }

    [Theory]
    [InlineData(WindowCloseReason.OSShutdown)]
    [InlineData(WindowCloseReason.ApplicationShutdown)]
    [InlineData(WindowCloseReason.OwnerWindowClosing)]
    public async Task Window_TheCrashReportIsOnItsWay_NeverHoldsAWindowsShutdownOrTheAppsEnd(WindowCloseReason reason)
    {
        // Arrange
        ViewModelBuilder builder = new();
        TaskCompletionSource<Result> answer = AnsweringLater(builder);
        ErrorReportViewModel report = builder.ErrorReport();
        report.OfferCrash(InMemoryCrashReportStore.Crash());

        // Act
        bool closed = await _fixture.Session.Dispatch(
            () =>
            {
                ErrorReportWindow window = new() { DataContext = report };
                bool isClosed = false;
                window.Closed += (_, _) => isClosed = true;
                window.Show();
                try
                {
                    Press(window, "SendErrorReportButton");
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
    public async Task Window_TheCrashReportWasNotSent_AsksAgain()
    {
        // Arrange
        ViewModelBuilder builder = new();
        Refusing(builder);
        ErrorReportViewModel report = builder.ErrorReport();
        report.OfferCrash(InMemoryCrashReportStore.Crash());

        // Act
        (object? Close, bool Enabled, string? Question, bool CommentEnabled) state = await _fixture.Session.Dispatch(
            async () =>
            {
                ErrorReportWindow window = new() { DataContext = report };
                window.Show();
                try
                {
                    Press(window, "SendErrorReportButton");
                    await WaitUntil(() => report.State == ErrorReportState.Failed);
                    window.UpdateLayout();
                    Button close = ButtonNamed(window, "CloseErrorReportButton");
                    return (
                        close.Content,
                        close.IsEffectivelyEnabled,
                        VisibleText(window, "CrashQuestionText"),
                        window.FindControl<TextBox>("CommentBox").ShouldNotBeNull().IsEffectivelyEnabled);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        // Assert
        state.Close.ShouldBe("Nie wysyłaj");
        state.Enabled.ShouldBeTrue();
        state.Question.ShouldBe("Ostatnio aplikacja zamknęła się z błędem. Wysłać raport?");
        state.CommentEnabled.ShouldBeTrue();
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("a line of the log\n", false)]
    public async Task Window_TheLog_IsShownOrSaidToBeMissing(string logText, bool isMissing)
    {
        // Arrange
        ViewModelBuilder builder = new();
        builder.LogReader.ReadTail(Arg.Any<long>()).Returns(logText);
        ErrorReportViewModel report = builder.ErrorReport();
        report.Offer(Failure);

        // Act
        (string? Missing, bool Box, string? Note, string? AlsoSent) state = await _fixture.Session.Dispatch(
            () => WithWindow(
                new ErrorReportWindow { DataContext = report },
                window => (
                    VisibleText(window, "LogMissingText"),
                    window.FindControl<TextBox>("LogPreviewBox").ShouldNotBeNull().IsEffectivelyVisible,
                    VisibleText(window, "ErrorReportNoteText"),
                    VisibleText(window, "AlsoSentText"))),
            CancellationToken.None);

        // Assert
        state.Missing.ShouldBe(isMissing ? "Nie udało się odczytać logu, więc raport go nie zawiera." : null);
        state.Box.ShouldBe(!isMissing);
        state.Note.ShouldNotBeNull().Contains("200 wierszy logu", StringComparison.Ordinal).ShouldBe(!isMissing);
        state.AlsoSent.ShouldBe("Sentry otrzyma też Twój adres IP, czas wysłania raportu i stałą nazwę programu.");
    }

    [Theory]
    [InlineData(ViewModelBuilder.InstallerLogText, false)]
    [InlineData("", true)]
    public async Task Window_AReportOfAFailedUpdate_NamesTheInstallersLog(string installerLog, bool isMissing)
    {
        // Arrange
        ViewModelBuilder builder = new();
        builder.InstallerLogReader.ReadTail(Arg.Any<long>()).Returns(installerLog);
        ErrorReportViewModel report = builder.ErrorReport();
        report.Offer(
            new ErrorReportFailure("update the app", "AppUpdate.InstallerFailed", "The installer ended with exit code 5. Version 0.3.0 was not installed."),
            ErrorReportLog.Installer);

        // Act
        (string? Label, string? Missing, string? Log, string? Note) state = await _fixture.Session.Dispatch(
            () => WithWindow(
                new ErrorReportWindow { DataContext = report },
                window => (
                    VisibleText(window, "LogLabelText"),
                    VisibleText(window, "LogMissingText"),
                    window.FindControl<TextBox>("LogPreviewBox").ShouldNotBeNull().Text,
                    VisibleText(window, "ErrorReportNoteText"))),
            CancellationToken.None);

        // Assert
        state.Label.ShouldBe("Log instalatora");
        state.Missing.ShouldBe(isMissing ? "Nie udało się odczytać logu instalatora, więc raport go nie zawiera." : null);
        (state.Log ?? string.Empty).ShouldBe(installerLog);
        state.Note.ShouldBe(isMissing ? "Raport trafi do Sentry, usługi, w której zbieramy błędy. Zawiera opis błędu oraz wersję programu i systemu Windows." : "Raport trafi do Sentry, usługi, w której zbieramy błędy. Zawiera opis błędu, wersję programu i systemu Windows oraz log instalatora z ostatniej próby aktualizacji.");
    }

    [Theory]
    [InlineData("the log of the newer error\n")]
    [InlineData("")]
    public async Task Window_OpenWhenANewerErrorTakesThePlace_ShowsTheNewerEventAndItsLog(string newerLog)
    {
        // Arrange: send, „Graj” again, "Pokaż, co wyślemy" during the send, and the second run fails.
        ViewModelBuilder builder = new();
        builder.LogReader.ReadTail(Arg.Any<long>()).Returns("the log of the first error\n", newerLog);
        TaskCompletionSource<Result> answer = AnsweringLater(builder);
        ErrorReportViewModel report = builder.ErrorReport();
        report.Offer(Failure);

        // Act
        (string? Event, string? Comment, string? Log, bool LogVisible, string? Missing) state = await _fixture.Session.Dispatch(
            async () =>
            {
                ErrorReportWindow window = new() { DataContext = report };
                window.Show();
                try
                {
                    TextBox comment = window.FindControl<TextBox>("CommentBox").ShouldNotBeNull();
                    comment.Text = "o pierwszym błędzie";
                    Press(window, "SendErrorReportButton");
                    report.Offer(Failure with { Message = "the newer error" });
                    answer.SetResult(Result.Success());
                    await WaitUntil(() => report.State == ErrorReportState.Ready);
                    window.UpdateLayout();
                    TextBox log = window.FindControl<TextBox>("LogPreviewBox").ShouldNotBeNull();
                    return (
                        window.FindControl<TextBox>("EventPreviewBox").ShouldNotBeNull().Text,
                        comment.Text,
                        log.Text,
                        log.IsEffectivelyVisible,
                        VisibleText(window, "LogMissingText"));
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        // Assert: the preview is what goes out with the next click.
        state.Event.ShouldNotBeNull().ShouldContain("the newer error");
        state.Comment.ShouldBeNullOrEmpty();
        (state.Log ?? string.Empty).ShouldBe(newerLog);
        state.LogVisible.ShouldBe(newerLog.Length > 0);
        (state.Missing is null).ShouldBe(newerLog.Length > 0);
    }

    [Fact]
    public async Task Window_AReportNextToAnErrorIsOnItsWay_LetsThePlayerCloseBecauseTheControlShowsTheAnswer()
    {
        // Arrange
        ViewModelBuilder builder = new();
        TaskCompletionSource<Result> answer = AnsweringLater(builder);
        ErrorReportViewModel report = builder.ErrorReport();
        report.Offer(Failure);

        // Act
        bool openAfterClose = await _fixture.Session.Dispatch(
            () =>
            {
                ErrorReportWindow window = new() { DataContext = report };
                window.Show();
                Press(window, "SendErrorReportButton");
                PlayersClose.Request(window);
                bool open = window.IsVisible;
                window.Close();
                return open;
            },
            CancellationToken.None);
        answer.SetResult(Result.Success());

        // Assert
        openAfterClose.ShouldBeFalse();
    }

    [Fact]
    public async Task Window_AFailedSendOnALaptopScreen_StaysInsideTheWorkArea()
    {
        // Arrange: the status, two buttons and the notice make the window taller after it opened.
        ViewModelBuilder builder = new();
        Refusing(builder);
        builder.Explorer.Open(Arg.Any<string>()).Returns(false);
        ErrorReportViewModel report = builder.ErrorReport();
        report.OfferCrash(InMemoryCrashReportStore.Crash());

        // Act
        (double Bottom, double Height, double GrownFrom) shown = await _fixture.Session.Dispatch(
            async () =>
            {
                ErrorReportWindow window = new() { DataContext = report, WorkAreaSource = () => LaptopWorkArea };
                window.Show();
                Dispatcher.UIThread.RunJobs();
                try
                {
                    window.Position = new PixelPoint(window.Position.X, LaptopWorkArea.Bottom - (int)window.ClientSize.Height);
                    double openedWith = window.ClientSize.Height;
                    Press(window, "SendErrorReportButton");
                    await WaitUntil(() => report.State == ErrorReportState.Failed);
                    window.UpdateLayout();
                    Press(window, "OpenLogFolderButton");
                    Dispatcher.UIThread.RunJobs();
                    return (window.Position.Y + window.ClientSize.Height, window.ClientSize.Height, openedWith);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        // Assert
        shown.Height.ShouldBeGreaterThan(shown.GrownFrom);
        shown.Bottom.ShouldBeLessThanOrEqualTo(LaptopWorkArea.Bottom);
    }

    [Fact]
    public async Task Window_AScreenShorterThanTheReport_IsCutToTheWorkAreaWhenItOpens()
    {
        // Arrange
        ErrorReportViewModel report = new ViewModelBuilder().ErrorReport();
        report.OfferCrash(InMemoryCrashReportStore.Crash());
        PixelRect workArea = new(0, 40, 1280, 400);

        // Act
        (int Top, double Height) shown = await _fixture.Session.Dispatch(
            () =>
            {
                ErrorReportWindow window = new()
                {
                    DataContext = report,
                    WorkAreaSource = () => workArea,
                    Position = new PixelPoint(0, 300)
                };
                window.Show();
                Dispatcher.UIThread.RunJobs();
                try
                {
                    return (window.Position.Y, window.ClientSize.Height);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        // Assert
        shown.Height.ShouldBeLessThanOrEqualTo(workArea.Height);
        shown.Top.ShouldBeGreaterThanOrEqualTo(workArea.Y);
        (shown.Top + shown.Height).ShouldBeLessThanOrEqualTo(workArea.Bottom);
    }

    [Fact]
    public async Task Window_AfterACrash_AsksAndOffersToDecline()
    {
        // Arrange
        ErrorReportViewModel report = new ViewModelBuilder().ErrorReport();
        report.OfferCrash(InMemoryCrashReportStore.Crash());

        // Act
        (string[] Buttons, bool Question, object? Close, string? Title) state = await _fixture.Session.Dispatch(
            () => WithWindow(
                new ErrorReportWindow { DataContext = report },
                window => (
                    VisibleButtons(window),
                    window.FindControl<TextBlock>("CrashQuestionText").ShouldNotBeNull().IsEffectivelyVisible,
                    window.FindControl<Button>("CloseErrorReportButton").ShouldNotBeNull().Content,
                    window.Title)),
            CancellationToken.None);

        // Assert: the window is the preview itself, so it offers none.
        state.Buttons.ShouldBe(["PrivacyPolicyButton", "SendErrorReportButton", "CloseErrorReportButton"]);
        state.Question.ShouldBeTrue();
        state.Close.ShouldBe("Nie wysyłaj");
        state.Title.ShouldBe("Raport o błędzie");
    }

    [Fact]
    public async Task Window_ACommentThePlayerTypes_AppearsInThePreview()
    {
        // Arrange
        ErrorReportViewModel report = new ViewModelBuilder().ErrorReport();
        report.Offer(Failure);

        // Act
        string? preview = await _fixture.Session.Dispatch(
            () => WithWindow(
                new ErrorReportWindow { DataContext = report },
                window =>
                {
                    window.FindControl<TextBox>("CommentBox").ShouldNotBeNull().Text = "gra się nie włącza";
                    return window.FindControl<TextBox>("EventPreviewBox")?.Text;
                }),
            CancellationToken.None);

        // Assert
        preview.ShouldNotBeNull().ShouldContain("gra się nie włącza");
    }

    [Fact]
    public async Task Window_TheCommentField_TakesNoMoreThanItsLabelSays()
    {
        // Arrange
        ErrorReportViewModel report = new ViewModelBuilder().ErrorReport();
        report.Offer(Failure);

        // Act
        int limit = await _fixture.Session.Dispatch(
            () => WithWindow(
                new ErrorReportWindow { DataContext = report },
                window => window.FindControl<TextBox>("CommentBox").ShouldNotBeNull().MaxLength),
            CancellationToken.None);

        // Assert
        limit.ShouldBe(1000);
    }

    [Fact]
    public async Task Window_AfterAFailedSend_OffersTheCopyAndTheLogFolder()
    {
        // Arrange
        ViewModelBuilder builder = new();
        Refusing(builder);
        ErrorReportViewModel report = builder.ErrorReport();
        report.Offer(Failure);
        await report.SendAsync();

        // Act
        string[] buttons = await _fixture.Session.Dispatch(
            () => WithWindow(new ErrorReportWindow { DataContext = report }, VisibleButtons),
            CancellationToken.None);

        // Assert
        buttons.ShouldBe(
            ["PrivacyPolicyButton", "SendErrorReportButton", "CopyErrorReportButton", "OpenLogFolderButton", "CloseErrorReportButton"]);
    }

    [Fact]
    public async Task Window_AfterASend_ShowsTheNumberAndOnlyTheCloseButton()
    {
        // Arrange
        ErrorReportViewModel report = new ViewModelBuilder().ErrorReport();
        report.Offer(Failure);
        await report.SendAsync();

        // Act
        (string[] Buttons, string? Status, bool Comment, string? AlsoSent) state = await _fixture.Session.Dispatch(
            () => WithWindow(
                new ErrorReportWindow { DataContext = report },
                window => (
                    VisibleButtons(window),
                    VisibleText(window, "SentErrorReportText"),
                    window.FindControl<TextBox>("CommentBox").ShouldNotBeNull().IsEffectivelyVisible,
                    VisibleText(window, "AlsoSentText"))),
            CancellationToken.None);

        // Assert
        state.Buttons.ShouldBe(["CloseErrorReportButton"]);
        state.Status.ShouldNotBeNull().ShouldStartWith("Raport wysłany. Numer raportu: ");
        state.Comment.ShouldBeFalse();
        state.AlsoSent.ShouldBeNull();
    }

    public ErrorReportWindowTests(HeadlessSessionFixture fixture)
    {
        _fixture = fixture;
    }

    private static TResult WithWindow<TWindow, TResult>(TWindow window, Func<TWindow, TResult> read)
        where TWindow : Window
    {
        window.Show();
        try
        {
            return read(window);
        }
        finally
        {
            window.Close();
        }
    }

    private static IEnumerable<ErrorReportPanel> Panels(Window window) => window.GetVisualDescendants().OfType<ErrorReportPanel>();

    /// <summary>A part of Avalonia's own controls, such as a scroll bar's arrow, has a name that starts with "PART_".</summary>
    private static string[] VisibleButtons(Control root) => root.GetVisualDescendants()
        .OfType<Button>()
        .Where(button => button is { IsEffectivelyVisible: true, Name: not null } && !button.Name.StartsWith("PART_", StringComparison.Ordinal))
        .Select(button => button.Name!)
        .ToArray();

    private static void Refusing(ViewModelBuilder builder) =>
        builder.SendReportHandler.Handle(Arg.Any<SendErrorReportCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure(DomainErrors.ErrorReport.LimitReached));

    private static TaskCompletionSource<Result> AnsweringLater(ViewModelBuilder builder)
    {
        TaskCompletionSource<Result> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        builder.SendReportHandler.Handle(Arg.Any<SendErrorReportCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ValueTask<Result>(answer.Task));
        return answer;
    }

    private static async Task<TResult> WithPanelAsync<TResult>(ErrorReportViewModel report, Func<ErrorReportPanel, Task<TResult>> read)
    {
        ErrorReportPanel panel = new() { DataContext = report };
        Window window = new() { Content = panel, Width = 420 };
        window.Show();
        try
        {
            return await read(panel);
        }
        finally
        {
            window.Close();
        }
    }

    /// <returns>What the player reads there, or <c>null</c> when the text is not drawn.</returns>
    private static string? VisibleText(Control root, string name) =>
        root.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(text => text.Name == name && text.IsEffectivelyVisible)?.Text;

    private static Button ButtonNamed(Control root, string name) =>
        root.GetVisualDescendants().OfType<Button>().Single(button => button.Name == name);

    /// <summary>Runs the command of a button the player could click. A hidden or disabled one fails the test.</summary>
    private static void Press(Control root, string name)
    {
        Button button = ButtonNamed(root, name);
        if (button is not { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Command: { } command })
        {
            throw new InvalidOperationException($"The player cannot click {name} now.");
        }

        command.Execute(button.CommandParameter);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            await Task.Delay(TimeSpan.FromMilliseconds(10), timeout.Token);
        }
    }

    private static void Click(Control root, string name) =>
        root.GetVisualDescendants().OfType<Button>().Single(button => button.Name == name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
}
