using Avalonia.Controls;
using Avalonia.Interactivity;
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
        builder.SendReportHandler.Handle(Arg.Any<SendErrorReportCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure(DomainErrors.ErrorReport.LimitReached));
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
                    window.GetVisualDescendants().OfType<SelectableTextBlock>().First(text => text.Name == "ErrorReportStatusText").Text,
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

    private static void Click(Control root, string name) =>
        root.GetVisualDescendants().OfType<Button>().Single(button => button.Name == name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
}
