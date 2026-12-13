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

        visible.ShouldBe([false, false, false]);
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

    [Fact]
    public async Task SendButton_AClick_SendsOneReport()
    {
        // Arrange
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        MainWindowViewModel viewModel = builder.MainWindow();

        // Act
        string? status = await _fixture.Session.Dispatch(
            async () =>
            {
                MainWindow window = new() { DataContext = viewModel };
                window.Show();
                try
                {
                    viewModel.PatchAndPlay.Report.Offer(Failure);
                    window.UpdateLayout();
                    ErrorReportPanel panel = window.FindControl<ErrorReportPanel>("PlayReport").ShouldNotBeNull();
                    Press(panel, "SendErrorReportButton");
                    await WaitUntil(() => viewModel.PatchAndPlay.Report.State == ErrorReportState.Sent);
                    return StatusOf(panel);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        // Assert
        builder.SentReports.ShouldHaveSingleItem();
        status.ShouldNotBeNull().ShouldContain(builder.SentReports[0].ReportNumber);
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
        TaskCompletionSource<Result> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        builder.SendReportHandler.Handle(Arg.Any<SendErrorReportCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ValueTask<Result>(answer.Task));
        ErrorReportViewModel report = builder.ErrorReport();
        report.OfferCrash(InMemoryCrashReportStore.Crash());

        // Act
        (object? Text, bool Enabled, bool Question, bool OpenAfterClose, bool EnabledLater, string? Status) state = await _fixture.Session.Dispatch(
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
                    PlayersClose.Request(window);
                    bool openAfterClose = window.IsVisible;
                    answer.SetResult(Result.Success());
                    await WaitUntil(() => report.State == ErrorReportState.Sent);
                    return (text, enabled, question, openAfterClose, close.IsEffectivelyEnabled, StatusOf(window));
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
        state.OpenAfterClose.ShouldBeTrue();
        state.EnabledLater.ShouldBeTrue();
        state.Status.ShouldNotBeNull().ShouldContain(builder.SentReports.ShouldHaveSingleItem().ReportNumber);
    }

    [Fact]
    public async Task Window_AReportNextToAnErrorIsOnItsWay_LetsThePlayerCloseBecauseTheControlShowsTheAnswer()
    {
        // Arrange
        ViewModelBuilder builder = new();
        TaskCompletionSource<Result> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        builder.SendReportHandler.Handle(Arg.Any<SendErrorReportCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ValueTask<Result>(answer.Task));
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
        (string[] Buttons, string? Status, bool Comment) state = await _fixture.Session.Dispatch(
            () => WithWindow(
                new ErrorReportWindow { DataContext = report },
                window => (
                    VisibleButtons(window),
                    StatusOf(window),
                    window.FindControl<TextBox>("CommentBox").ShouldNotBeNull().IsEffectivelyVisible)),
            CancellationToken.None);

        // Assert
        state.Buttons.ShouldBe(["CloseErrorReportButton"]);
        state.Status.ShouldNotBeNull().ShouldStartWith("Raport wysłany. Numer raportu: ");
        state.Comment.ShouldBeFalse();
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

    private static string? StatusOf(Control root) =>
        root.GetVisualDescendants().OfType<SelectableTextBlock>().First(text => text.Name == "ErrorReportStatusText").Text;

    /// <summary>Runs the command the drawn button is bound to, as a click does, and only when a click could.</summary>
    private static void Press(Control root, string name)
    {
        Button button = root.GetVisualDescendants().OfType<Button>().Single(candidate => candidate.Name == name);
        if (button.IsEffectivelyEnabled)
        {
            button.Command?.Execute(button.CommandParameter);
        }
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
