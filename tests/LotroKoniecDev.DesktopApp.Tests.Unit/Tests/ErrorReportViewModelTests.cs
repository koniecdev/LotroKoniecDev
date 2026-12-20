using System.Text.Json;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;
using LotroKoniecDev.DesktopApp.Tests.Unit.Shared;
using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Tests.Shared;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Tests;

/// <summary>The report next to an error (spec 0020): what the player sees, and that only a click sends.</summary>
public sealed class ErrorReportViewModelTests
{
    private static readonly ErrorReportFailure Failure = new("launch", "GameLaunch.LaunchFailed", @"C:\Users\Łukasz\Games is locked");

    private static readonly ErrorReportFailure UpdateFailure = new(
        "update the app", DomainErrors.AppUpdate.InstallerFailedCode, "The installer ended with exit code 5. Version 0.3.0 was not installed.");

    private readonly ViewModelBuilder _builder = new();
    private readonly ErrorReportViewModel _sut;

    public static TheoryData<Error, string> FailedSends() => new()
    {
        {
            DomainErrors.ErrorReport.NetworkError("no such host"),
            "Nie udało się wysłać raportu. Sprawdź połączenie z internetem i spróbuj ponownie. " +
            "Możesz też skopiować raport i wysłać go nam na Discordzie."
        },
        {
            DomainErrors.ErrorReport.LimitReached,
            "Sentry nie przyjmuje teraz więcej raportów. Spróbuj ponownie później. " +
            "Możesz też skopiować raport i wysłać go nam na Discordzie."
        },
        {
            DomainErrors.ErrorReport.Refused(400),
            "Nie udało się wysłać raportu. Spróbuj ponownie później. " +
            "Możesz też skopiować raport i wysłać go nam na Discordzie."
        }
    };

    [Fact]
    public async Task Offer_ThePlayerReadsWritesAndCopiesButDoesNotClickSend_SendsNothing()
    {
        // Act: everything the player can do without the one click that sends.
        _sut.Offer(Failure);
        _sut.Comment = "a comment";
        string preview = _sut.EventText + _sut.LogText;
        await _sut.CopyAsync();
        _sut.OpenLogFolderCommand.Execute(null);
        _sut.OpenPrivacyPolicyCommand.Execute(null);
        _sut.Clear();

        // Assert
        preview.ShouldNotBeEmpty();
        _builder.SendReportHandler.ReceivedCalls().ShouldBeEmpty();
    }

    [Fact]
    public void AfterTheBuild_NothingFailedYet_EveryTextIsEmpty()
    {
        _sut.Comment.ShouldBeEmpty();
        _sut.EventText.ShouldBeEmpty();
        _sut.LogText.ShouldBeEmpty();
        _sut.IsLogMissing.ShouldBeFalse();
    }

    [Fact]
    public void Comment_TheFieldHandsOverNothing_IsAnEmptyComment()
    {
        // Arrange
        _sut.Offer(Failure);

        // Act
        _sut.Comment = null!;

        // Assert
        _sut.Comment.ShouldBeEmpty();
        _sut.EventText.ShouldNotContain("comment");
    }

    [Fact]
    public void Offer_AnError_ReportsItWithTheInstalledVersionAndTheLogUpToNow()
    {
        // Arrange
        DateTimeOffset before = DateTimeOffset.UtcNow;

        // Act
        _sut.Offer(Failure);

        // Assert
        JsonElement sent = JsonDocument.Parse(_sut.EventText).RootElement;
        sent.GetProperty("release").GetString().ShouldBe("lotro-po-polsku@0.2.0");
        sent.GetProperty("level").GetString().ShouldBe("error");
        sent.GetProperty("timestamp").GetDateTimeOffset().ShouldBeInRange(before.AddSeconds(-1), DateTimeOffset.UtcNow);
        sent.GetProperty("contexts").GetProperty("os").GetProperty("version").GetString().ShouldBe(Environment.OSVersion.Version.ToString());
        _sut.LogText.ShouldBe(ViewModelBuilder.LogText);
    }

    [Fact]
    public async Task SendAsync_OneClick_SendsOnceWhatThePreviewShows()
    {
        // Arrange
        _sut.Offer(Failure);
        _sut.Comment = "„Graj” nie działa";
        (string eventText, string logText) = (_sut.EventText, _sut.LogText);

        // Act
        await _sut.SendAsync();

        // Assert
        ErrorReportPayload sent = _builder.SentReports.ShouldHaveSingleItem();
        sent.EventJson.ShouldBe(eventText);
        sent.LogText.ShouldBe(logText);
        eventText.ShouldContain("„Graj” nie działa");
        eventText.ShouldContain("%USERPROFILE%");
        eventText.ShouldNotContain("Łukasz");
    }

    [Fact]
    public async Task SendAsync_ASuccess_ShowsTheNumberInPlaceOfTheButtons()
    {
        // Arrange
        _sut.Offer(Failure);

        // Act
        await _sut.SendAsync();

        // Assert
        string number = _builder.SentReports.ShouldHaveSingleItem().ReportNumber;
        _sut.StatusText.ShouldBeNull();
        _sut.SentText.ShouldBe(
            $"Raport wysłany. Numer raportu: {number}. Podaj ten numer na Discordzie, jeśli chcesz coś dopisać albo poprosić o usunięcie raportu.");
        _sut.IsChoiceVisible.ShouldBeFalse();
        _sut.IsFailed.ShouldBeFalse();
        _sut.IsVisible.ShouldBeTrue();
        _sut.SendCommand.CanExecute(null).ShouldBeFalse();
    }

    [Theory]
    [MemberData(nameof(FailedSends))]
    public async Task SendAsync_AFailure_SaysWhyAndOffersTheOtherWays(Error error, string expectedStatus)
    {
        // Arrange
        Answering(Result.Failure(error));
        _sut.Offer(Failure);

        // Act
        await _sut.SendAsync();

        // Assert
        _sut.StatusText.ShouldBe(expectedStatus);
        _sut.IsFailed.ShouldBeTrue();
        _sut.IsChoiceVisible.ShouldBeTrue();
        _sut.SendText.ShouldBe("Wyślij ponownie");
        _sut.SendCommand.CanExecute(null).ShouldBeTrue();
        _sut.CopyCommand.CanExecute(null).ShouldBeTrue();
    }

    [Fact]
    public async Task Clear_AfterAFailedSend_TakesTheWholeControlAway()
    {
        // Arrange: the player already read why it was not sent.
        Answering(Result.Failure(DomainErrors.ErrorReport.LimitReached));
        _sut.Offer(Failure);
        await _sut.SendAsync();

        // Act
        _sut.Clear();

        // Assert
        _sut.IsVisible.ShouldBeFalse();
        _sut.StatusText.ShouldBeNull();
        _sut.NoticeText.ShouldBeNull();
    }

    [Fact]
    public async Task SendAsync_AHandlerThatThrows_EndsAsAFailedSend()
    {
        // Arrange
        using CapturingLoggerFactory loggerFactory = new();
        _builder.ErrorReportLogger = new Logger<ErrorReportViewModel>(loggerFactory);
        InvalidOperationException bug = new("bug");
        _builder.SendReportHandler.Handle(Arg.Any<SendErrorReportCommand>(), Arg.Any<CancellationToken>())
            .Returns<ValueTask<Result>>(_ => throw bug);
        ErrorReportViewModel sut = _builder.ErrorReport();
        sut.Offer(Failure);

        // Act
        await sut.SendAsync();

        // Assert
        sut.IsFailed.ShouldBeTrue();
        loggerFactory.Entries.Where(entry => entry.Exception == bug).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Error);
    }

    [Fact]
    public async Task SendAsync_ARetryWithAChangedComment_KeepsTheReportsNumber()
    {
        // Arrange: Sentry counts two reports with one number once.
        Answering(Result.Failure(DomainErrors.ErrorReport.NetworkError("no such host")));
        _sut.Offer(Failure);
        await _sut.SendAsync();

        // Act
        Answering(Result.Success());
        _sut.Comment = "teraz z komentarzem";
        await _sut.SendAsync();

        // Assert
        _builder.SentReports.Count.ShouldBe(2);
        _builder.SentReports[1].ReportNumber.ShouldBe(_builder.SentReports[0].ReportNumber);
        _builder.SentReports[1].EventJson.ShouldContain("teraz z komentarzem");
        _sut.IsChoiceVisible.ShouldBeFalse();
    }

    [Fact]
    public async Task SendAsync_ASecondClickWhileTheFirstIsOnItsWay_SendsNoSecondReport()
    {
        // Arrange
        TaskCompletionSource<Result> answer = AnsweringLater();
        _sut.Offer(Failure);

        // Act
        Task first = _sut.SendAsync();
        string? statusMeanwhile = _sut.StatusText;
        bool commentEditableMeanwhile = _sut.IsCommentEditable;
        await _sut.SendAsync();
        answer.SetResult(Result.Success());
        await first;

        // Assert
        statusMeanwhile.ShouldBe("Wysyłam raport…");
        commentEditableMeanwhile.ShouldBeFalse();
        _builder.SentReports.Count.ShouldBe(1);
    }

    [Theory]
    [InlineData(true, ErrorReportState.Sent)]
    [InlineData(false, ErrorReportState.Failed)]
    public async Task Clear_WhileTheReportIsOnItsWay_KeepsItUntilTheAnswerIsOnScreen(bool isSent, ErrorReportState expectedState)
    {
        // Arrange: the player sends and clicks „Graj” again at once. Nothing else shows them the number.
        TaskCompletionSource<Result> answer = AnsweringLater();
        _sut.Offer(Failure);
        Task send = _sut.SendAsync();

        // Act
        _sut.Clear();
        ErrorReportState meanwhile = _sut.State;
        answer.SetResult(isSent ? Result.Success() : Result.Failure(DomainErrors.ErrorReport.LimitReached));
        await send;

        // Assert
        meanwhile.ShouldBe(ErrorReportState.Sending);
        _sut.State.ShouldBe(expectedState);
        (isSent ? _sut.SentText : _sut.StatusText).ShouldNotBeNull()
            .ShouldContain(isSent ? _builder.SentReports[0].ReportNumber : "Sentry nie przyjmuje");
    }

    /// <summary>The four orders of one story: the player sends, retries, and the retry fails again.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Offer_ANewerErrorAroundTheAnswer_ShowsItsReportAndWhatBecameOfTheEarlierOne(bool isSent, bool answerComesFirst)
    {
        // Arrange
        TaskCompletionSource<Result> answer = AnsweringLater();
        _sut.Offer(Failure);
        Task send = _sut.SendAsync();
        _sut.Clear();

        // Act
        if (answerComesFirst)
        {
            answer.SetResult(isSent ? Result.Success() : Result.Failure(DomainErrors.ErrorReport.LimitReached));
            await send;
        }

        _sut.Offer(Failure with { Message = "another error" });
        answer.TrySetResult(isSent ? Result.Success() : Result.Failure(DomainErrors.ErrorReport.LimitReached));
        await send;

        // Assert: what the player sees must not depend on who was faster.
        string firstNumber = _builder.SentReports.ShouldHaveSingleItem().ReportNumber;
        _sut.State.ShouldBe(ErrorReportState.Ready);
        _sut.StatusText.ShouldBeNull();
        _sut.SentText.ShouldBe(isSent ? ErrorReportTexts.Sent(firstNumber) : null);
        _sut.NoticeText.ShouldBe(isSent ? null : "Poprzedniego raportu nie udało się wysłać.");
        _sut.EventText.ShouldContain("another error");
        _sut.EventText.ShouldNotContain(firstNumber);
    }

    [Fact]
    public async Task SendAsync_TheReportThatWaited_IsNotOfferedAgainOnceItIsSent()
    {
        // Arrange
        _sut.Offer(Failure);
        TaskCompletionSource<Result> answer = AnsweringLater();
        Task send = _sut.SendAsync();
        _sut.Offer(Failure with { Message = "another error" });
        answer.SetResult(Result.Success());
        await send;

        // Act
        Answering(Result.Success());
        await _sut.SendAsync();

        // Assert
        _sut.State.ShouldBe(ErrorReportState.Sent);
        _sut.IsChoiceVisible.ShouldBeFalse();
        _builder.SentReports.Count.ShouldBe(2);
        _sut.SentText.ShouldBe(ErrorReportTexts.Sent(_builder.SentReports[1].ReportNumber));
    }

    [Fact]
    public async Task Offer_ANewerErrorWhileTheReportIsOnItsWay_WaitsForTheAnswer()
    {
        // Arrange: a failed send can still be repeated, so its control must not go before the answer.
        TaskCompletionSource<Result> answer = AnsweringLater();
        _sut.Offer(Failure);
        Task send = _sut.SendAsync();

        // Act
        _sut.Offer(Failure with { Message = "another error" });
        (ErrorReportState state, string text) = (_sut.State, _sut.EventText);
        answer.SetResult(Result.Success());
        await send;

        // Assert
        state.ShouldBe(ErrorReportState.Sending);
        text.ShouldNotContain("another error");
    }

    [Fact]
    public async Task SentText_EverythingButANewSend_LeavesTheNumberOnScreen()
    {
        // Arrange
        _sut.Offer(Failure);
        await _sut.SendAsync();
        string first = ErrorReportTexts.Sent(_builder.SentReports[0].ReportNumber);

        // Act
        _sut.OpenPrivacyPolicyCommand.Execute(null);
        await _sut.CopyAsync();
        _sut.Clear();
        (string? Text, bool IsVisible, bool HasButtons) afterAClear = (_sut.SentText, _sut.IsVisible, _sut.IsChoiceVisible);
        _sut.Offer(Failure);
        _sut.Clear();
        string? afterAnErrorNobodyReported = _sut.SentText;
        _sut.Offer(Failure);
        await _sut.SendAsync();

        // Assert
        afterAClear.ShouldBe((first, true, false));
        afterAnErrorNobodyReported.ShouldBe(first);
        _sut.SentText.ShouldBe(ErrorReportTexts.Sent(_builder.SentReports[1].ReportNumber));
    }

    [Fact]
    public async Task Clear_AfterANewerErrorThatStillWaits_ForgetsTheNewerOne()
    {
        // Arrange: the newer error is gone again before the answer comes.
        TaskCompletionSource<Result> answer = AnsweringLater();
        _sut.Offer(Failure);
        Task send = _sut.SendAsync();

        // Act
        _sut.Offer(Failure with { Message = "another error" });
        _sut.Clear();
        answer.SetResult(Result.Success());
        await send;

        // Assert
        _sut.State.ShouldBe(ErrorReportState.Sent);
        _sut.IsChoiceVisible.ShouldBeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Offer_AfterACommentThatWasNeverSent_StartsWithNoCommentAndNoNotice(bool clearedInBetween)
    {
        // Arrange: "Wyślij raport" shows no comment, so one left from an earlier error would go out unseen.
        _sut.Offer(Failure);
        _sut.Comment = "o poprzednim błędzie";
        await _sut.CopyAsync();

        // Act
        if (clearedInBetween)
        {
            _sut.Clear();
        }

        _sut.Offer(Failure);

        // Assert
        _sut.Comment.ShouldBeEmpty();
        _sut.EventText.ShouldNotContain("comment");
        _sut.NoticeText.ShouldBeNull();
    }

    [Fact]
    public async Task Comment_AChangeDuringOrAfterTheSend_IsRefusedSoThePreviewStaysWhatWentOut()
    {
        // Arrange
        TaskCompletionSource<Result> answer = AnsweringLater();
        _sut.Offer(Failure);
        _sut.Comment = "to wyszło";
        Task send = _sut.SendAsync();

        // Act
        _sut.Comment = "zmiana w trakcie";
        answer.SetResult(Result.Success());
        await send;
        _sut.Comment = "zmiana po wysłaniu";

        // Assert
        _sut.Comment.ShouldBe("to wyszło");
        _sut.EventText.ShouldBe(_builder.SentReports.ShouldHaveSingleItem().EventJson);
    }

    [Fact]
    public async Task SendAsync_NothingToReport_SendsNothing()
    {
        // Act
        await _sut.SendAsync();

        // Assert
        _builder.SendReportHandler.ReceivedCalls().ShouldBeEmpty();
        _sut.IsVisible.ShouldBeFalse();
    }

    [Fact]
    public async Task CopyAsync_AnOfferedReport_CopiesBothTexts()
    {
        // Arrange
        _sut.Offer(Failure);

        // Act
        await _sut.CopyAsync();

        // Assert
        await _builder.Clipboard.Received(1).SetTextAsync($"{_sut.EventText}\n\n{_sut.LogText}");
        _sut.NoticeText.ShouldBe("Raport skopiowany.");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CopyAsync_AClipboardThatRefuses_SaysSo(bool throws)
    {
        // Arrange: another program can hold the Windows clipboard.
        _builder.Clipboard.SetTextAsync(Arg.Any<string>())
            .Returns(_ => throws ? throw new TimeoutException("the clipboard is busy") : Task.FromResult(false));
        _sut.Offer(Failure);

        // Act
        await _sut.CopyAsync();

        // Assert
        _sut.NoticeText.ShouldBe("Nie udało się skopiować raportu.");
    }

    [Fact]
    public async Task CopyAsync_AClipboardThatThrows_LogsItAsInformation()
    {
        // Arrange: another program holding the clipboard is normal (#977).
        using CapturingLoggerFactory loggerFactory = new();
        _builder.ErrorReportLogger = new Logger<ErrorReportViewModel>(loggerFactory);
        TimeoutException fault = new("the clipboard is busy");
        _builder.Clipboard.SetTextAsync(Arg.Any<string>()).Returns(Task.FromException<bool>(fault));
        ErrorReportViewModel sut = _builder.ErrorReport();
        sut.Offer(Failure);

        // Act
        await sut.CopyAsync();

        // Assert
        loggerFactory.Entries.Where(entry => entry.Exception == fault).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Information);
    }

    [Fact]
    public void OpenLogFolderCommand_ExplorerDoesNotStart_ShowsThePath()
    {
        // Arrange
        _builder.Explorer.Open(ViewModelBuilder.LogFolder).Returns(false);
        _sut.Offer(Failure);

        // Act
        _sut.OpenLogFolderCommand.Execute(null);

        // Assert
        _sut.NoticeText.ShouldBe($"Nie udało się otworzyć: {ViewModelBuilder.LogFolder}");
    }

    [Fact]
    public void OpenPrivacyPolicyCommand_AClick_OpensTheDesktopAppSection()
    {
        // Act
        _sut.OpenPrivacyPolicyCommand.Execute(null);

        // Assert
        _builder.Explorer.Received(1).Open("https://auth.lotro-translator.pl/Account/PrivacyPolicy#desktop-app");
        _sut.NoticeText.ShouldBeNull();
    }

    [Theory]
    [InlineData(1000, 1000)]
    [InlineData(1001, 1000)]
    public void Comment_ATextOverTheLimit_IsCutSoTheReportCanStillBeBuilt(int length, int expectedLength)
    {
        // Arrange
        _sut.Offer(Failure);

        // Act
        _sut.Comment = new string('a', length);

        // Assert
        _sut.Comment.Length.ShouldBe(expectedLength);
        _sut.EventText.ShouldContain(new string('a', expectedLength));
    }

    [Fact]
    public void Comment_AnEmojiCutAtTheLimit_IsLeftOutWhole()
    {
        // Arrange: the emoji's two characters are the 1000th and the 1001st. The text field cuts at its own limit
        // first, so it hands over only the first one. xUnit cannot pass half an emoji as a theory row.
        const string emoji = "🗡";
        string letters = new('a', 999);
        _sut.Offer(Failure);

        // Act
        _sut.Comment = letters + emoji;
        string afterAPaste = _sut.Comment;
        _sut.Comment = letters + emoji[0];
        string afterTheField = _sut.Comment;

        // Assert
        afterAPaste.ShouldBe(letters);
        afterTheField.ShouldBe(letters);
        _sut.EventText.ShouldNotContain(@"\u", Case.Insensitive);
    }

    [Fact]
    public void OfferCrash_AnUpdateRanSinceTheCrash_ReportsTheVersionAndTheLogOfTheRunThatCrashed()
    {
        // Arrange
        _builder.LogReader.ReadTail(1234).Returns("the last line before the crash\n");

        // Act
        _sut.OfferCrash(InMemoryCrashReportStore.Crash());

        // Assert
        _sut.EventText.ShouldContain("lotro-po-polsku@0.1.1");
        _sut.EventText.ShouldContain("2026-12-13T10:00:00.000Z");
        _sut.EventText.ShouldContain("\"fatal\"");
        _sut.LogText.ShouldBe("the last line before the crash\n");
        _sut.IsCrashQuestionVisible.ShouldBeTrue();
        _sut.CloseText.ShouldBe("Nie wysyłaj");
    }

    [Fact]
    public async Task OfferCrash_AfterTheSend_TheQuestionIsAnsweredAndTheWindowOnlyCloses()
    {
        // Arrange
        _sut.OfferCrash(InMemoryCrashReportStore.Crash());

        // Act
        await _sut.SendAsync();

        // Assert
        _sut.IsCrashQuestionVisible.ShouldBeFalse();
        _sut.CloseText.ShouldBe("Zamknij");
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("a line\n", false)]
    public void Offer_ALogThatCannotBeRead_IsSaidInTheWindow(string logText, bool isMissing)
    {
        // Arrange
        _builder.LogReader.ReadTail(Arg.Any<long>()).Returns(logText);

        // Act
        _sut.Offer(Failure);

        // Assert
        _sut.IsLogMissing.ShouldBe(isMissing);
    }

    [Fact]
    public void Offer_AFailedUpdate_ShowsTheInstallersLogUnderItsOwnTexts()
    {
        // Act
        _sut.Offer(UpdateFailure, ErrorReportLog.Installer);

        // Assert: the texts the owner approved on #1723.
        _sut.LogText.ShouldBe(ViewModelBuilder.InstallerLogText);
        _sut.NoteText.ShouldBe("Raport trafi do Sentry, usługi, w której zbieramy błędy. Zawiera opis błędu, wersję programu i systemu Windows oraz log instalatora z ostatniej próby aktualizacji.");
        _sut.LogLabel.ShouldBe("Log instalatora");
        _sut.LogMissingText.ShouldBe("Nie udało się odczytać logu instalatora, więc raport go nie zawiera.");
    }

    [Fact]
    public async Task Offer_AFailedUpdateThePlayerReadsAndCopies_SendsNothingWithoutTheClick()
    {
        // Act
        _sut.Offer(UpdateFailure, ErrorReportLog.Installer);
        string preview = _sut.EventText + _sut.LogText;
        await _sut.CopyAsync();
        _sut.OpenLogFolderCommand.Execute(null);

        // Assert
        preview.ShouldNotBeEmpty();
        _builder.SendReportHandler.ReceivedCalls().ShouldBeEmpty();
    }

    [Fact]
    public async Task SendAsync_AFailedUpdate_SendsThePreviewUnderTheInstallersLogName()
    {
        // Arrange
        _sut.Offer(UpdateFailure, ErrorReportLog.Installer);
        string previewedLog = _sut.LogText;

        // Act
        await _sut.SendAsync();

        // Assert
        ErrorReportPayload sent = _builder.SentReports.ShouldHaveSingleItem();
        sent.LogText.ShouldBe(previewedLog);
        sent.AttachmentFileName.ShouldBe("update-install.log");
    }

    [Fact]
    public void Offer_AnInstallersLogOfMoreThan200Lines_KeepsEveryLine()
    {
        // Arrange: the log of one attempt is sent whole (owner decision on #1723).
        string installerLog = string.Concat(Enumerable.Range(1, 300).Select(line => $"line {line}\r\n"));
        _builder.InstallerLogReader.ReadTail(Arg.Any<long>()).Returns(installerLog);

        // Act
        _sut.Offer(UpdateFailure, ErrorReportLog.Installer);

        // Assert
        _sut.LogText.ShouldBe(installerLog);
    }

    [Fact]
    public void Offer_AnInstallersLogThatCannotBeRead_SaysSoAndPromisesNoLog()
    {
        // Arrange
        _builder.InstallerLogReader.ReadTail(Arg.Any<long>()).Returns(string.Empty);

        // Act
        _sut.Offer(UpdateFailure, ErrorReportLog.Installer);

        // Assert
        _sut.IsLogMissing.ShouldBeTrue();
        _sut.NoteText.ShouldBe("Raport trafi do Sentry, usługi, w której zbieramy błędy. Zawiera opis błędu oraz wersję programu i systemu Windows.");
        _sut.LogMissingText.ShouldBe("Nie udało się odczytać logu instalatora, więc raport go nie zawiera.");
    }

    [Fact]
    public void OpenLogFolderCommand_AReportOfAFailedUpdate_OpensTheInstallersFolder()
    {
        // Arrange
        _builder.Explorer.Open(ViewModelBuilder.InstallerLogFolder).Returns(false);
        _sut.Offer(UpdateFailure, ErrorReportLog.Installer);

        // Act
        _sut.OpenLogFolderCommand.Execute(null);

        // Assert
        _sut.NoticeText.ShouldBe($"Nie udało się otworzyć: {ViewModelBuilder.InstallerLogFolder}");
    }

    [Fact]
    public void Offer_AnErrorOfTheAppAfterAFailedUpdate_ShowsTheAppsLogUnderItsTexts()
    {
        // Arrange
        _sut.Offer(UpdateFailure, ErrorReportLog.Installer);

        // Act
        _sut.Offer(Failure);

        // Assert
        _sut.LogText.ShouldBe(ViewModelBuilder.LogText);
        _sut.LogLabel.ShouldBe("Ostatnie wiersze logu");
        _sut.NoteText.ShouldContain("ostatnie 200 wierszy logu");
    }

    [Fact]
    public async Task Offer_AFailedUpdateWhileAReportIsOnItsWay_ShowsTheInstallersLogOnceTheAnswerIsOnScreen()
    {
        // Arrange
        TaskCompletionSource<Result> answer = AnsweringLater();
        _sut.Offer(Failure);
        Task send = _sut.SendAsync();

        // Act
        _sut.Offer(UpdateFailure, ErrorReportLog.Installer);
        string labelMeanwhile = _sut.LogLabel;
        answer.SetResult(Result.Success());
        await send;

        // Assert
        labelMeanwhile.ShouldBe("Ostatnie wiersze logu");
        _sut.LogLabel.ShouldBe("Log instalatora");
        _sut.LogText.ShouldBe(ViewModelBuilder.InstallerLogText);
    }

    public ErrorReportViewModelTests()
    {
        _sut = _builder.ErrorReport();
    }

    private TaskCompletionSource<Result> AnsweringLater()
    {
        TaskCompletionSource<Result> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _builder.SendReportHandler.Handle(Arg.Any<SendErrorReportCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ValueTask<Result>(answer.Task));
        return answer;
    }

    private void Answering(Result result) =>
        _builder.SendReportHandler.Handle(Arg.Any<SendErrorReportCommand>(), Arg.Any<CancellationToken>()).Returns(result);
}
