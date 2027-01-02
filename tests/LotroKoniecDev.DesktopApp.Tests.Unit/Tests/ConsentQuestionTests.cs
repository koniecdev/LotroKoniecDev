using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Avalonia.Threading;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation.Consent;
using LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation.ViewModels;
using LotroKoniecDev.DesktopApp.Tests.Unit.Shared;
using LotroKoniecDev.Domain.Core.Monads;
using Microsoft.Extensions.Logging.Abstractions;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Tests;

/// <summary>The question after the main window opens (spec 0021, "The question").</summary>
/// <remarks>Every window closes in a <c>finally</c>: the session is shared.</remarks>
[Collection(HeadlessSessionCollection.Name)]
public sealed class ConsentQuestionTests
{
    private readonly HeadlessSessionFixture _fixture;
    private readonly ViewModelBuilder _builder = new();

    [Fact]
    public async Task Show_TheQuestion_HasTwoUntickedBoxesUnderPolishTextsAndDalej()
    {
        (string? Title, bool?[] Boxes, List<string?> Texts, object? Continue) shown = await _fixture.Session.Dispatch(
            () => WithWindow(window => (
                window.Title,
                window.GetLogicalDescendants().OfType<CheckBox>().Select(box => box.IsChecked).ToArray(),
                window.GetLogicalDescendants().OfType<TextBlock>().Select(text => text.Text).ToList(),
                window.FindControl<Button>("ConsentContinueButton")?.Content)),
            CancellationToken.None);

        // Never ticked in advance (Planet49), one box per purpose.
        shown.Title.ShouldBe("Zgody");
        shown.Boxes.ShouldBe([false, false]);
        shown.Texts.ShouldContain("Wysyłaj raporty o błędach automatycznie");
        shown.Texts.ShouldContain("Wysyłaj statystyki użycia");
        shown.Texts.ShouldContain(text => text != null && text.Contains("w każdej chwili zmienić w ustawieniach programu", StringComparison.Ordinal));
        shown.Continue.ShouldBe("Dalej");
    }

    [Fact]
    public async Task Continue_WithNoBoxTicked_SavesBothOffAndCloses()
    {
        // Arrange
        _builder.Consent.MarkAsked();

        // Act
        bool closed = await _fixture.Session.Dispatch(
            () => WithWindow(window =>
            {
                Click(window, "ConsentContinueButton");
                return !window.IsVisible;
            }),
            CancellationToken.None);

        // Assert
        closed.ShouldBeTrue();
        _builder.Consent.AllowsCrashReports.ShouldBeFalse();
        _builder.Consent.AllowsUsageStatistics.ShouldBeFalse();
        _builder.ConsentFile.WriteCount.ShouldBe(2);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Continue_TheTickedBoxes_TurnsOnOnlyThosePurposes(bool crashReports, bool usageStatistics)
    {
        // Arrange
        ConsentViewModel viewModel = _builder.ConsentQuestion();
        viewModel.AllowsCrashReports = crashReports;
        viewModel.AllowsUsageStatistics = usageStatistics;

        // Act
        bool saved = viewModel.Continue();

        // Assert
        saved.ShouldBeTrue();
        _builder.Consent.AllowsCrashReports.ShouldBe(crashReports);
        _builder.Consent.AllowsUsageStatistics.ShouldBe(usageStatistics);
    }

    [Fact]
    public void Continue_AWriteThatFails_StaysOpenWithTheErrorAndAReport()
    {
        // Arrange
        _builder.ConsentFile.WriteFailure = new IOException("the disk is full");
        ConsentViewModel viewModel = _builder.ConsentQuestion();
        bool closeRequested = false;
        viewModel.CloseRequested += (_, _) => closeRequested = true;
        viewModel.AllowsUsageStatistics = true;

        // Act
        bool saved = viewModel.Continue();

        // Assert: the answer still holds until the app closes.
        saved.ShouldBeFalse();
        closeRequested.ShouldBeFalse();
        viewModel.ErrorText.ShouldBe("Nie udało się zapisać zgody. Twój wybór działa do zamknięcia programu, a przy następnym uruchomieniu program zapyta o zgody od nowa.");
        viewModel.Report.EventText.ShouldContain("Consent.SaveFailed");
        _builder.Consent.AllowsUsageStatistics.ShouldBeTrue();
    }

    [Fact]
    public async Task Close_ByThePlayer_SavesNothing()
    {
        // Arrange
        _builder.Consent.MarkAsked();

        // Act
        await _fixture.Session.Dispatch(
            () => WithWindow(window =>
            {
                window.FindControl<CheckBox>("UsageStatisticsBox")!.IsChecked = true;
                window.Close();
                return true;
            }),
            CancellationToken.None);

        // Assert
        _builder.Consent.AllowsUsageStatistics.ShouldBeFalse();
        _builder.ConsentFile.WriteCount.ShouldBe(1);
    }

    [Fact]
    public async Task Show_OnAShortScreen_KeepsTheWindowInsideTheWorkArea()
    {
        // Arrange: a laptop at 125 % has less room than the question needs, and "Dalej" must stay reachable (#1463).
        PixelRect workArea = new(0, 0, 1280, 360);

        // Act
        (double Height, double Bottom) shown = await _fixture.Session.Dispatch(
            () =>
            {
                ConsentWindow window = new() { DataContext = _builder.ConsentQuestion(), WorkAreaSource = () => workArea };
                window.Show();
                Dispatcher.UIThread.RunJobs();
                try
                {
                    return (window.ClientSize.Height, window.Position.Y + window.ClientSize.Height);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        // Assert
        shown.Height.ShouldBeLessThanOrEqualTo(workArea.Height);
        shown.Bottom.ShouldBeLessThanOrEqualTo(workArea.Bottom);
    }

    [Fact]
    public async Task Close_WhileAReportOfAFailedSaveIsOnItsWay_IsRefusedAndDalejWaits()
    {
        // Arrange: the window then holds the only copy of the report's number (spec 0020).
        _builder.ConsentFile.WriteFailure = new IOException("the disk is full");
        TaskCompletionSource<Result> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _builder.SendReportHandler.Handle(Arg.Any<SendErrorReportCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ValueTask<Result>(answer.Task));

        // Act
        (bool OpenDuring, bool DalejDuring, bool DalejAfter, bool OpenAfter) state = await _fixture.Session.Dispatch(
            async () =>
            {
                ConsentViewModel viewModel = _builder.ConsentQuestion();
                ConsentWindow window = new() { DataContext = viewModel };
                window.Show();
                Dispatcher.UIThread.RunJobs();
                try
                {
                    Click(window, "ConsentContinueButton");
                    viewModel.Report.SendCommand.Execute(null);
                    Dispatcher.UIThread.RunJobs();
                    PlayersClose.Request(window);
                    bool openDuring = window.IsVisible;
                    bool dalejDuring = window.FindControl<Button>("ConsentContinueButton")!.IsEffectivelyEnabled;
                    answer.SetResult(Result.Success());
                    await WaitUntil(() => viewModel.Report.State == ErrorReportState.Sent);
                    Dispatcher.UIThread.RunJobs();
                    bool dalejAfter = window.FindControl<Button>("ConsentContinueButton")!.IsEffectivelyEnabled;
                    PlayersClose.Request(window);
                    return (openDuring, dalejDuring, dalejAfter, window.IsVisible);
                }
                finally
                {
                    answer.TrySetResult(Result.Success());
                    window.Close();
                }
            },
            CancellationToken.None);

        // Assert
        state.OpenDuring.ShouldBeTrue();
        state.DalejDuring.ShouldBeFalse();
        state.DalejAfter.ShouldBeTrue();
        state.OpenAfter.ShouldBeFalse();
    }

    [Theory]
    [InlineData(WindowCloseReason.OSShutdown)]
    [InlineData(WindowCloseReason.ApplicationShutdown)]
    [InlineData(WindowCloseReason.OwnerWindowClosing)]
    public async Task Close_ByWindowsOrTheAppWhileItsReportIsOnItsWay_NeverWaits(WindowCloseReason reason)
    {
        // Arrange
        _builder.ConsentFile.WriteFailure = new IOException("the disk is full");
        TaskCompletionSource<Result> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _builder.SendReportHandler.Handle(Arg.Any<SendErrorReportCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ValueTask<Result>(answer.Task));

        // Act
        bool closed = await _fixture.Session.Dispatch(
            () =>
            {
                ConsentViewModel viewModel = _builder.ConsentQuestion();
                ConsentWindow window = new() { DataContext = viewModel };
                window.Show();
                Dispatcher.UIThread.RunJobs();
                bool isClosed = false;
                window.Closed += (_, _) => isClosed = true;
                try
                {
                    Click(window, "ConsentContinueButton");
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
    public async Task Close_AfterADalejWhoseWriteFailed_KeepsTheBoxesAsThePlayerLastSawThem()
    {
        // Arrange: the app must never send against what the window showed when it closed.
        _builder.ConsentFile.WriteFailure = new IOException("the disk is full");

        // Act
        await _fixture.Session.Dispatch(
            () =>
            {
                ConsentWindow window = new() { DataContext = _builder.ConsentQuestion() };
                window.Show();
                Dispatcher.UIThread.RunJobs();
                try
                {
                    window.FindControl<CheckBox>("UsageStatisticsBox")!.IsChecked = true;
                    Click(window, "ConsentContinueButton");
                    window.FindControl<CheckBox>("UsageStatisticsBox")!.IsChecked = false;
                    PlayersClose.Request(window);
                    return true;
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        // Assert
        _builder.Consent.AllowsUsageStatistics.ShouldBeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Close_AfterADalejWhoseWriteFailed_HoldsTheBoxesBeforeTheWindowSaysItClosed(bool isTickedAtTheClose)
    {
        // Arrange: the end of the dialog starts the statistics, so the boxes must be in use by then.
        _builder.ConsentFile.WriteFailure = new IOException("the disk is full");
        bool? allowedAtClosed = null;

        // Act
        await _fixture.Session.Dispatch(
            () =>
            {
                ConsentWindow window = new() { DataContext = _builder.ConsentQuestion() };
                window.Closed += (_, _) => allowedAtClosed = _builder.Consent.AllowsUsageStatistics;
                window.Show();
                Dispatcher.UIThread.RunJobs();
                try
                {
                    window.FindControl<CheckBox>("UsageStatisticsBox")!.IsChecked = !isTickedAtTheClose;
                    Click(window, "ConsentContinueButton");
                    window.FindControl<CheckBox>("UsageStatisticsBox")!.IsChecked = isTickedAtTheClose;
                    PlayersClose.Request(window);
                    return true;
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        // Assert
        allowedAtClosed.ShouldBe(isTickedAtTheClose);
    }

    [Fact]
    public void Texts_OfVersionOne_SayWhatEachBoxCovers()
    {
        // A change of what a box covers must move ConsentTexts.Version, so the old consents end (spec 0021).
        ConsentTexts.Version.ShouldBe(1);
        ConsentTexts.Intro.ShouldBe(
            "Czy LOTRO po Polsku może wysyłać nam dane bez Twojego kliknięcia? Obie zgody są dobrowolne, a program działa tak samo bez nich.");
        ConsentTexts.CommonNote.ShouldBe(
            "Dane trafiają do Sentry, usługi, w której zbieramy błędy, na serwery w UE. Sentry otrzymuje też Twój adres IP. " +
            "Każdą zgodę możesz w każdej chwili zmienić w ustawieniach programu. Cofnięcie zgody nie usuwa tego, co już wysłano.");
        ConsentTexts.SettingsNote.ShouldBe("Zmiana działa od razu i zostaje zapisana. „Anuluj” jej nie cofa.");
        ConsentTexts.CrashReportsNote.ShouldBe(
            "Gdy program zamknie się z błędem, przy następnym uruchomieniu sam wyśle raport o tym błędzie, bez pytania. " +
            "Raport zawiera to samo, co raport wysyłany przyciskiem: opis błędu, wersję programu, systemu Windows i .NET " +
            "oraz ostatnie 200 wierszy logu. Mogą w nim zostać nazwy, których program nie rozpozna. " +
            "Inne błędy nadal wysyłasz przyciskiem „Wyślij raport”.");
        ConsentTexts.UsageStatisticsNote.ShouldBe(
            "Przy każdym uruchomieniu program wysyła wersję programu i czas startu, a przy następnym także to, czy " +
            "poprzednie uruchomienie zakończyło się błędem i kiedy się zakończyło. Dołącza do tego losowy numer instalacji " +
            "i losowy numer uruchomienia. Dzięki temu wiemy, ilu graczy ma daną wersję i jak często program się wywraca. " +
            "Numer instalacji jest nowy przy każdej wersji programu, a żaden z tych numerów nie powstaje z danych o Tobie " +
            "ani o komputerze.");
    }

    [Theory]
    [InlineData("Wysyłaj raporty o błędach automatycznie", "przy następnym uruchomieniu sam wyśle raport", true, false)]
    [InlineData("Wysyłaj statystyki użycia", "losowy numer instalacji", false, true)]
    public async Task TickAndContinue_TheBoxThePlayerReads_TurnsOnOnlyItsPurposeAndSitsOverItsNote(
        string label, string notePart, bool crashReports, bool usageStatistics)
    {
        // Act: the box is found by the text the player reads, never by its name.
        string?[] note = await _fixture.Session.Dispatch(
            () => WithWindow(window =>
            {
                CheckBox box = BoxLabelled(window, label);
                string?[] texts = ((Panel)box.Parent!).Children.OfType<TextBlock>().Select(text => text.Text).ToArray();
                box.IsChecked = true;
                Click(window, "ConsentContinueButton");
                return texts;
            }),
            CancellationToken.None);

        // Assert
        note.ShouldHaveSingleItem().ShouldNotBeNull().ShouldContain(notePart);
        _builder.Consent.AllowsCrashReports.ShouldBe(crashReports);
        _builder.Consent.AllowsUsageStatistics.ShouldBe(usageStatistics);
    }

    [Fact]
    public async Task ClickPrivacyPolicy_ExplorerDoesNotStart_ShowsTheAddressInTheWindow()
    {
        // Arrange: the report panel stays hidden while there is no report, so its notice would show nothing.
        _builder.Explorer.Open(Arg.Any<string>()).Returns(false);

        // Act
        (bool Shown, string? Text) error = await _fixture.Session.Dispatch(
            () => WithWindow(window =>
            {
                Click(window, "ConsentPrivacyPolicyButton");
                TextBlock line = window.FindControl<TextBlock>("ConsentErrorText")!;
                return (line.IsEffectivelyVisible, line.Text);
            }),
            CancellationToken.None);

        // Assert
        error.Shown.ShouldBeTrue();
        error.Text.ShouldBe("Nie udało się otworzyć: https://auth.lotro-translator.pl/Account/PrivacyPolicy#desktop-app");
    }

    [Fact]
    public void OpenPrivacyPolicy_AClickThatWorksAfterAFailedSave_GoesBackToTheSaveErrorAndKeepsItsReport()
    {
        // Arrange
        _builder.ConsentFile.WriteFailure = new IOException("the disk is full");
        ConsentViewModel viewModel = _builder.ConsentQuestion();
        viewModel.Continue();
        _builder.Explorer.Open(Arg.Any<string>()).Returns(false);
        viewModel.OpenPrivacyPolicyCommand.Execute(null);
        _builder.Explorer.Open(Arg.Any<string>()).Returns(true);

        // Act
        viewModel.OpenPrivacyPolicyCommand.Execute(null);

        // Assert
        viewModel.ErrorText.ShouldBe("Nie udało się zapisać zgody. Twój wybór działa do zamknięcia programu, a przy następnym uruchomieniu program zapyta o zgody od nowa.");
        viewModel.Report.IsVisible.ShouldBeTrue();
    }

    [Fact]
    public void OpenPrivacyPolicy_AClickThatWorksAfterAFailedOne_TakesTheAddressAwayAndClaimsNoFailedSave()
    {
        // Arrange
        ConsentViewModel viewModel = _builder.ConsentQuestion();
        _builder.Explorer.Open(Arg.Any<string>()).Returns(false);
        viewModel.OpenPrivacyPolicyCommand.Execute(null);
        _builder.Explorer.Open(Arg.Any<string>()).Returns(true);

        // Act
        viewModel.OpenPrivacyPolicyCommand.Execute(null);

        // Assert
        viewModel.ErrorText.ShouldBeNull();
        viewModel.IsErrorVisible.ShouldBeFalse();
    }

    [Fact]
    public void OpenPrivacyPolicy_ExplorerDoesNotStart_ShowsTheAddress()
    {
        // Arrange
        _builder.Explorer.Open(Arg.Any<string>()).Returns(false);
        ConsentViewModel viewModel = _builder.ConsentQuestion();

        // Act
        viewModel.OpenPrivacyPolicyCommand.Execute(null);

        // Assert
        viewModel.ErrorText.ShouldBe("Nie udało się otworzyć: https://auth.lotro-translator.pl/Account/PrivacyPolicy#desktop-app");
    }

    [Fact]
    public void Continue_AWriteAndADeleteThatFail_SaysBothConsentsWillBeOffAsTheFileOnDiskHasThem()
    {
        // Arrange: the app writes "asked, both off" before the window shows (#1737, owner decision on the text).
        _builder.Consent.MarkAsked();
        _builder.ConsentFile.WriteFailure = new IOException("held by another program");
        _builder.ConsentFile.DeleteFailure = new IOException("held by another program");
        ConsentViewModel viewModel = _builder.ConsentQuestion();
        viewModel.AllowsCrashReports = true;

        // Act
        viewModel.Continue();

        // Assert
        viewModel.ErrorText.ShouldBe(
            "Nie udało się zapisać zgody. Twój wybór działa do zamknięcia programu, a przy następnym uruchomieniu obie zgody będą wyłączone. Możesz je włączyć w ustawieniach programu.");
        ConsentStore nextStart = NextStart();
        nextStart.IsQuestionDue.ShouldBeFalse();
        nextStart.AllowsCrashReports.ShouldBeFalse();
        nextStart.AllowsUsageStatistics.ShouldBeFalse();
    }

    [Fact]
    public void Continue_AWriteThatFailsAfterTheAskedRecord_DeletesItSoTheNextStartAsksAgain()
    {
        // Arrange
        _builder.Consent.MarkAsked();
        _builder.ConsentFile.WriteFailure = new IOException("the disk is full");
        ConsentViewModel viewModel = _builder.ConsentQuestion();
        viewModel.AllowsUsageStatistics = true;

        // Act
        viewModel.Continue();

        // Assert
        viewModel.ErrorText.ShouldBe(
            "Nie udało się zapisać zgody. Twój wybór działa do zamknięcia programu, a przy następnym uruchomieniu program zapyta o zgody od nowa.");
        NextStart().IsQuestionDue.ShouldBeTrue();
    }

    [Fact]
    public void OpenPrivacyPolicy_AClickThatWorksAfterASaveWhoseDeleteFailed_GoesBackToThatSavesText()
    {
        // Arrange
        _builder.Consent.MarkAsked();
        _builder.ConsentFile.WriteFailure = new IOException("held by another program");
        _builder.ConsentFile.DeleteFailure = new IOException("held by another program");
        ConsentViewModel viewModel = _builder.ConsentQuestion();
        viewModel.Continue();
        _builder.Explorer.Open(Arg.Any<string>()).Returns(false);
        viewModel.OpenPrivacyPolicyCommand.Execute(null);
        _builder.Explorer.Open(Arg.Any<string>()).Returns(true);

        // Act
        viewModel.OpenPrivacyPolicyCommand.Execute(null);

        // Assert
        viewModel.ErrorText.ShouldBe(
            "Nie udało się zapisać zgody. Twój wybór działa do zamknięcia programu, a przy następnym uruchomieniu obie zgody będą wyłączone. Możesz je włączyć w ustawieniach programu.");
    }

    [Fact]
    public void Continue_AgainWhenTheWriteNowWorks_SavesTheTicksAndClosesTheWindow()
    {
        // Arrange
        _builder.Consent.MarkAsked();
        _builder.ConsentFile.WriteFailure = new IOException("held by another program");
        ConsentViewModel viewModel = _builder.ConsentQuestion();
        viewModel.AllowsUsageStatistics = true;
        viewModel.Continue();
        _builder.ConsentFile.WriteFailure = null;
        int closeRequests = 0;
        viewModel.CloseRequested += (_, _) => closeRequests++;

        // Act
        bool saved = viewModel.Continue();

        // Assert
        saved.ShouldBeTrue();
        closeRequests.ShouldBe(1);
        viewModel.ErrorText.ShouldBeNull();
        ConsentStore nextStart = NextStart();
        nextStart.IsQuestionDue.ShouldBeFalse();
        nextStart.AllowsUsageStatistics.ShouldBeTrue();
        nextStart.AllowsCrashReports.ShouldBeFalse();
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Closed_AfterAFailedDalej_LeavesTheDiskSoTheNextStartDoesWhatTheErrorSaid(
        bool deleteWorkedAtDalej, bool writeWorksAtTheClose)
    {
        // Arrange: the error said "asks again" after a delete that worked, and "both off" after one that failed.
        _builder.Consent.MarkAsked();
        _builder.ConsentFile.WriteFailure = new IOException("held by another program");
        _builder.ConsentFile.DeleteFailure = deleteWorkedAtDalej ? null : new IOException("held by another program");
        ConsentViewModel viewModel = _builder.ConsentQuestion();
        viewModel.AllowsCrashReports = true;
        viewModel.AllowsUsageStatistics = true;
        viewModel.Continue();
        string? onDisk = _builder.ConsentFile.Contents;
        int writes = _builder.ConsentFile.WriteCount;
        _builder.ConsentFile.WriteFailure = writeWorksAtTheClose ? null : new IOException("the disk is full");
        _builder.ConsentFile.DeleteFailure = null;

        // Act
        viewModel.Closed();

        // Assert
        _builder.ConsentFile.Contents.ShouldBe(onDisk);
        _builder.ConsentFile.WriteCount.ShouldBe(writes);
        ConsentStore nextStart = NextStart();
        nextStart.IsQuestionDue.ShouldBe(deleteWorkedAtDalej);
        nextStart.AllowsCrashReports.ShouldBeFalse();
        nextStart.AllowsUsageStatistics.ShouldBeFalse();
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    public void Closed_ABoxChangedAfterAFailedDalej_KeepsBothBoxesAsLastSeenForThisRun(
        bool bothAtDalej, bool crashReportsAtTheClose, bool usageStatisticsAtTheClose)
    {
        // Arrange
        _builder.ConsentFile.WriteFailure = new IOException("the disk is full");
        ConsentViewModel viewModel = _builder.ConsentQuestion();
        viewModel.AllowsCrashReports = bothAtDalej;
        viewModel.AllowsUsageStatistics = bothAtDalej;
        viewModel.Continue();
        viewModel.AllowsCrashReports = crashReportsAtTheClose;
        viewModel.AllowsUsageStatistics = usageStatisticsAtTheClose;

        // Act
        viewModel.Closed();

        // Assert
        _builder.Consent.AllowsCrashReports.ShouldBe(crashReportsAtTheClose);
        _builder.Consent.AllowsUsageStatistics.ShouldBe(usageStatisticsAtTheClose);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Closed_AfterAFailedDalejThenASwitchInTheSettings_SavesBothBoxesAsTheSettingsShowThem(bool deleteWorkedAtDalej)
    {
        // Arrange
        _builder.Consent.MarkAsked();
        _builder.ConsentFile.WriteFailure = new IOException("held by another program");
        _builder.ConsentFile.DeleteFailure = deleteWorkedAtDalej ? null : new IOException("held by another program");
        ConsentViewModel question = _builder.ConsentQuestion();
        question.AllowsCrashReports = true;
        question.AllowsUsageStatistics = true;
        question.Continue();
        question.Closed();
        _builder.ConsentFile.WriteFailure = null;
        _builder.ConsentFile.DeleteFailure = null;
        SettingsViewModel settings = _builder.Settings();
        settings.BeginEdit();

        // Act
        settings.AllowsCrashReports = false;

        // Assert
        settings.AllowsUsageStatistics.ShouldBeTrue();
        settings.IsErrorVisible.ShouldBeFalse();
        ConsentStore nextStart = NextStart();
        nextStart.IsQuestionDue.ShouldBeFalse();
        nextStart.AllowsCrashReports.ShouldBeFalse();
        nextStart.AllowsUsageStatistics.ShouldBeTrue();
    }

    [Fact]
    public void Closed_AfterAFailedDalejWhoseDeleteWorked_LeavesNoFileWhenTheWriteStillFails()
    {
        // Arrange
        _builder.Consent.MarkAsked();
        _builder.ConsentFile.WriteFailure = new IOException("the disk is full");
        ConsentViewModel viewModel = _builder.ConsentQuestion();
        viewModel.AllowsCrashReports = true;
        viewModel.Continue();

        // Act
        viewModel.Closed();

        // Assert
        _builder.ConsentFile.Contents.ShouldBeNull();
        NextStart().IsQuestionDue.ShouldBeTrue();
    }

    [Fact]
    public void Closed_AfterAFailedDalejWhoseDeleteFailed_KeepsAskedBothOffWhenTheWriteStillFails()
    {
        // Arrange
        _builder.Consent.MarkAsked();
        _builder.ConsentFile.WriteFailure = new IOException("held by another program");
        _builder.ConsentFile.DeleteFailure = new IOException("held by another program");
        ConsentViewModel viewModel = _builder.ConsentQuestion();
        viewModel.AllowsCrashReports = true;
        viewModel.Continue();

        // Act
        viewModel.Closed();

        // Assert
        ConsentStore nextStart = NextStart();
        nextStart.IsQuestionDue.ShouldBeFalse();
        nextStart.AllowsCrashReports.ShouldBeFalse();
        nextStart.AllowsUsageStatistics.ShouldBeFalse();
    }

    internal static CheckBox BoxLabelled(Window window, string label) =>
        window.GetVisualDescendants().OfType<CheckBox>()
            .Single(box => box.GetLogicalDescendants().OfType<TextBlock>().Any(text => text.Text == label));

    public ConsentQuestionTests(HeadlessSessionFixture fixture)
    {
        _fixture = fixture;
    }

    private T WithWindow<T>(Func<ConsentWindow, T> act)
    {
        ConsentWindow window = new() { DataContext = _builder.ConsentQuestion() };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            return act(window);
        }
        finally
        {
            window.Close();
        }
    }

    private static void Click(Window window, string buttonName)
    {
        Button button = window.FindControl<Button>(buttonName)!;
        button.Command!.Execute(button.CommandParameter);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>A store nothing has loaded, over the same file, as the next start reads it.</summary>
    private ConsentStore NextStart() => new(_builder.ConsentFile, TimeProvider.System, NullLogger<ConsentStore>.Instance);
}
