using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;
using LotroKoniecDev.DesktopApp.Tests.Unit.Shared;
using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Tests;

/// <summary>The report next to an error (spec 0020): what the player sees, and that only a click sends.</summary>
public sealed class ErrorReportViewModelTests
{
    private static readonly ErrorReportFailure Failure = new("launch", "GameLaunch.LaunchFailed", @"C:\Users\Łukasz\Games is locked");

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
        _sut.StatusText.ShouldBe(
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
    public async Task SendAsync_AHandlerThatThrows_EndsAsAFailedSend()
    {
        // Arrange
        _builder.SendReportHandler.Handle(Arg.Any<SendErrorReportCommand>(), Arg.Any<CancellationToken>())
            .Returns<ValueTask<Result>>(_ => throw new InvalidOperationException("bug"));
        _sut.Offer(Failure);

        // Act
        await _sut.SendAsync();

        // Assert
        _sut.IsFailed.ShouldBeTrue();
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
        TaskCompletionSource<Result> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _builder.SendReportHandler.Handle(Arg.Any<SendErrorReportCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ValueTask<Result>(answer.Task));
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
    [InlineData(true)]
    [InlineData(false)]
    public async Task SendAsync_TheAnswerComesAfterANewError_SaysNothingAboutTheNewOne(bool replaced)
    {
        // Arrange
        TaskCompletionSource<Result> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _builder.SendReportHandler.Handle(Arg.Any<SendErrorReportCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ValueTask<Result>(answer.Task));
        _sut.Offer(Failure);
        Task send = _sut.SendAsync();

        // Act
        if (replaced)
        {
            _sut.Offer(Failure with { Message = "another error" });
        }
        else
        {
            _sut.Clear();
        }

        answer.SetResult(Result.Success());
        await send;

        // Assert
        _sut.State.ShouldBe(replaced ? ErrorReportState.Ready : ErrorReportState.Hidden);
        _sut.StatusText.ShouldBeNull();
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
    public void Comment_AnEmojiAtTheLimit_IsLeftOutWholeAndNotCutInHalf()
    {
        // Arrange
        _sut.Offer(Failure);

        // Act: the emoji's two characters are the 1000th and the 1001st.
        _sut.Comment = new string('a', 999) + "🗡";

        // Assert
        _sut.Comment.ShouldBe(new string('a', 999));
        _sut.EventText.ShouldNotContain("\uFFFD");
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

    public ErrorReportViewModelTests()
    {
        _sut = _builder.ErrorReport();
    }

    private void Answering(Result result) =>
        _builder.SendReportHandler.Handle(Arg.Any<SendErrorReportCommand>(), Arg.Any<CancellationToken>()).Returns(result);
}
