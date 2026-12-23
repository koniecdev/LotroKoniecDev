using System.Text.Json;
using LotroKoniecDev.DesktopApp.Presentation.Consent;
using LotroKoniecDev.DesktopApp.Tests.Unit.Shared;
using LotroKoniecDev.Tests.Shared;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Tests;

/// <summary>The player's two consents in <c>consent.json</c> (spec 0021, "The consent file").</summary>
public sealed class ConsentStoreTests
{
    private static readonly DateTimeOffset AnsweredAt = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset Now = new(2026, 12, 15, 8, 30, 0, TimeSpan.Zero);

    private readonly InMemoryConsentFile _file = new();
    private readonly FakeTimeProvider _time = new(Now);

    [Fact]
    public void Load_NoFile_TurnsBothOffAndAsks()
    {
        // Act
        ConsentStore sut = Loaded();

        // Assert
        sut.IsQuestionDue.ShouldBeTrue();
        sut.AllowsCrashReports.ShouldBeFalse();
        sut.AllowsUsageStatistics.ShouldBeFalse();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void Load_AnAnswerToTheseTexts_UsesEachBoxOnItsOwn(bool crashReports, bool usageStatistics)
    {
        // Arrange
        _file.Contents = ViewModelBuilder.ConsentJson(crashReports, usageStatistics);

        // Act
        ConsentStore sut = Loaded();

        // Assert
        sut.IsQuestionDue.ShouldBeFalse();
        sut.AllowsCrashReports.ShouldBe(crashReports);
        sut.AllowsUsageStatistics.ShouldBe(usageStatistics);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void Load_AnAnswerToOtherTexts_EndsBothConsentsAsksAgainAndLogsInformation(int versionsAway)
    {
        // Arrange: a consent covers only the texts the player read, older or newer (an app put back after an update).
        _file.Contents = ViewModelBuilder.ConsentJson(true, true, textVersion: ConsentTexts.Version + versionsAway);
        using CapturingLoggerFactory loggerFactory = new();

        // Act
        ConsentStore sut = Loaded(loggerFactory.CreateLogger<ConsentStore>());

        // Assert
        sut.IsQuestionDue.ShouldBeTrue();
        sut.AllowsCrashReports.ShouldBeFalse();
        sut.AllowsUsageStatistics.ShouldBeFalse();
        loggerFactory.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Information);
    }

    [Fact]
    public void MarkAsked_BeforeAnyReadWithAWriteThatFails_KeepsBothOffForThisRun()
    {
        // Arrange: a later read of the file must not bring back the answer the failed write was to replace.
        _file.Contents = ViewModelBuilder.ConsentJson(crashReports: true, usageStatistics: true);
        _file.WriteFailure = new IOException("the disk is full");
        ConsentStore sut = new(_file, _time, NullLogger<ConsentStore>.Instance);

        // Act
        sut.MarkAsked();

        // Assert
        sut.AllowsCrashReports.ShouldBeFalse();
        sut.AllowsUsageStatistics.ShouldBeFalse();
        sut.IsQuestionDue.ShouldBeFalse();
    }

    [Fact]
    public void AllowsCrashReports_BeforeAnyLoad_ReadsTheAnswerOnDisk()
    {
        // Arrange: no caller can ask before the answer on disk is known.
        _file.Contents = ViewModelBuilder.ConsentJson(crashReports: true, usageStatistics: false);
        ConsentStore sut = new(_file, _time, NullLogger<ConsentStore>.Instance);

        // Act
        bool allowed = sut.AllowsCrashReports;

        // Assert
        allowed.ShouldBeTrue();
        sut.IsQuestionDue.ShouldBeFalse();
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{"textVersion":1,"askedAt":"2026-12-14T10:00:00Z","crashReports":{"allowed":true,"changedAt":"2026-12-14T10:00:00Z"}}""")]
    [InlineData("""{"textVersion":1,"askedAt":"2026-12-14T10:00:00Z","crashReports":{"allowed":"true","changedAt":"2026-12-14T10:00:00Z"},"usageStatistics":{"allowed":true,"changedAt":"2026-12-14T10:00:00Z"}}""")]
    [InlineData("""{"textVersion":1,"askedAt":"2026-12-14T10:00:00Z","crashReports":null,"usageStatistics":{"allowed":true,"changedAt":"2026-12-14T10:00:00Z"}}""")]
    [InlineData("""{"textVersion":1,"crashReports":{"allowed":true,"changedAt":"2026-12-14T10:00:00Z"},"usageStatistics":{"allowed":true,"changedAt":"2026-12-14T10:00:00Z"}}""")]
    public void Load_AFileThatIsNotAnAnswer_TurnsBothOffAndAsks(string contents)
    {
        // Arrange: any program of the player can write this file (ADR-0067 §7).
        _file.Contents = contents;

        // Act
        ConsentStore sut = Loaded();

        // Assert
        sut.IsQuestionDue.ShouldBeTrue();
        sut.AllowsCrashReports.ShouldBeFalse();
        sut.AllowsUsageStatistics.ShouldBeFalse();
    }

    [Fact]
    public void Load_AFileThatCannotBeRead_TurnsBothOffAndLogsAWarning()
    {
        // Arrange
        _file.Contents = ViewModelBuilder.ConsentJson(true, true);
        _file.ReadFailure = new IOException("the disk refused");
        using CapturingLoggerFactory loggerFactory = new();

        // Act
        ConsentStore sut = Loaded(loggerFactory.CreateLogger<ConsentStore>());

        // Assert
        sut.AllowsCrashReports.ShouldBeFalse();
        loggerFactory.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Warning);
    }

    [Fact]
    public void Load_ASecondTime_KeepsTheAnswerInUse()
    {
        // Arrange
        ConsentStore sut = Loaded();
        sut.Answer(allowsCrashReports: true, allowsUsageStatistics: false);
        _file.Contents = ViewModelBuilder.ConsentJson(false, false);

        // Act
        sut.Load();

        // Assert
        sut.AllowsCrashReports.ShouldBeTrue();
    }

    [Fact]
    public void MarkAsked_WritesBothOffForTheseTexts()
    {
        // Arrange
        ConsentStore sut = Loaded();

        // Act
        bool written = sut.MarkAsked();

        // Assert
        written.ShouldBeTrue();
        sut.IsQuestionDue.ShouldBeFalse();
        JsonElement saved = JsonDocument.Parse(_file.Contents.ShouldNotBeNull()).RootElement;
        saved.GetProperty("textVersion").GetInt32().ShouldBe(ConsentTexts.Version);
        saved.GetProperty("askedAt").GetDateTimeOffset().ShouldBe(Now);
        saved.GetProperty("crashReports").GetProperty("allowed").GetBoolean().ShouldBeFalse();
        saved.GetProperty("usageStatistics").GetProperty("allowed").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public void MarkAsked_AWriteThatFails_ReportsItSoTheQuestionStaysHidden()
    {
        // Arrange
        _file.WriteFailure = new UnauthorizedAccessException("read-only");
        ConsentStore sut = Loaded();

        // Act
        bool written = sut.MarkAsked();

        // Assert
        written.ShouldBeFalse();
        sut.LastSaveFailure.ShouldNotBeNull().Code.ShouldBe("Consent.SaveFailed");
    }

    [Fact]
    public void Answer_OneBoxChanged_KeepsWhenTheQuestionWasAskedAndTheOtherBoxsTime()
    {
        // Arrange
        _file.Contents = ViewModelBuilder.ConsentJson(crashReports: true, usageStatistics: false);
        ConsentStore sut = Loaded();

        // Act
        sut.SetUsageStatistics(true);

        // Assert
        JsonElement saved = JsonDocument.Parse(_file.Contents.ShouldNotBeNull()).RootElement;
        saved.GetProperty("askedAt").GetDateTimeOffset().ShouldBe(AnsweredAt);
        saved.GetProperty("crashReports").GetProperty("changedAt").GetDateTimeOffset().ShouldBe(AnsweredAt);
        saved.GetProperty("usageStatistics").GetProperty("allowed").GetBoolean().ShouldBeTrue();
        saved.GetProperty("usageStatistics").GetProperty("changedAt").GetDateTimeOffset().ShouldBe(Now);
    }

    [Fact]
    public void Answer_WithNoAnswerBeforeIt_RecordsNowAsWhenTheQuestionWasAsked()
    {
        // Arrange
        ConsentStore sut = Loaded();

        // Act
        sut.Answer(allowsCrashReports: true, allowsUsageStatistics: false);

        // Assert
        JsonElement saved = JsonDocument.Parse(_file.Contents.ShouldNotBeNull()).RootElement;
        saved.GetProperty("askedAt").GetDateTimeOffset().ShouldBe(Now);
    }

    [Fact]
    public void SetCrashReports_TurnsOnlyThatPurposeOn()
    {
        // Arrange
        _file.Contents = ViewModelBuilder.ConsentJson(false, false);
        ConsentStore sut = Loaded();

        // Act
        sut.SetCrashReports(true);

        // Assert
        sut.AllowsCrashReports.ShouldBeTrue();
        sut.AllowsUsageStatistics.ShouldBeFalse();
    }

    [Fact]
    public void Answer_AWriteThatFails_KeepsTheAnswerForThisRun()
    {
        // Arrange
        ConsentStore sut = Loaded();
        _file.WriteFailure = new IOException("the disk is full");
        int changes = 0;
        sut.Changed += (_, _) => changes++;

        // Act
        bool written = sut.Answer(allowsCrashReports: true, allowsUsageStatistics: true);

        // Assert
        written.ShouldBeFalse();
        sut.AllowsCrashReports.ShouldBeTrue();
        sut.AllowsUsageStatistics.ShouldBeTrue();
        changes.ShouldBe(1);
    }

    [Fact]
    public void Answer_AWriteThatFailsAndADeleteThatWorks_LeavesNoFileSoTheNextStartAsksWithBothOff()
    {
        // Arrange: the player takes a consent back on a full disk (#1737).
        _file.Contents = ViewModelBuilder.ConsentJson(crashReports: true, usageStatistics: true);
        ConsentStore sut = Loaded();
        _file.WriteFailure = new IOException("the disk is full");

        // Act
        bool written = sut.SetUsageStatistics(false);

        // Assert
        written.ShouldBeFalse();
        sut.IsDeletedAfterFailedSave.ShouldBeTrue();
        _file.Contents.ShouldBeNull();
        ConsentStore nextStart = Loaded();
        nextStart.IsQuestionDue.ShouldBeTrue();
        nextStart.AllowsCrashReports.ShouldBeFalse();
        nextStart.AllowsUsageStatistics.ShouldBeFalse();
    }

    [Fact]
    public void Answer_AWriteAndADeleteThatFail_KeepsTheOldFileAndLogsTheDeleteAsAWarning()
    {
        // Arrange
        string onDisk = ViewModelBuilder.ConsentJson(crashReports: true, usageStatistics: true);
        _file.Contents = onDisk;
        using CapturingLoggerFactory loggerFactory = new();
        ConsentStore sut = Loaded(loggerFactory.CreateLogger<ConsentStore>());
        _file.WriteFailure = new IOException("the disk is full");
        UnauthorizedAccessException deleteFailure = new("read-only");
        _file.DeleteFailure = deleteFailure;

        // Act
        bool written = sut.SetCrashReports(false);

        // Assert: the old answer comes back at the next start, and the screen must say so.
        written.ShouldBeFalse();
        sut.IsDeletedAfterFailedSave.ShouldBeFalse();
        _file.Contents.ShouldBe(onDisk);
        loggerFactory.Entries.ShouldContain(entry => entry.Exception == deleteFailure && entry.Level == LogLevel.Warning);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Answer_AWithdrawalWhoseWriteFails_HoldsForThisRunWhateverTheDelete(bool deleteWorks)
    {
        // Arrange: every automatic send asks the answer in memory, so nothing goes out after the "off" in this run.
        _file.Contents = ViewModelBuilder.ConsentJson(crashReports: true, usageStatistics: true);
        ConsentStore sut = Loaded();
        _file.WriteFailure = new IOException("the disk is full");
        _file.DeleteFailure = deleteWorks ? null : new IOException("held by another program");
        int changes = 0;
        sut.Changed += (_, _) => changes++;

        // Act
        sut.Answer(allowsCrashReports: false, allowsUsageStatistics: false);

        // Assert
        sut.AllowsCrashReports.ShouldBeFalse();
        sut.AllowsUsageStatistics.ShouldBeFalse();
        sut.IsQuestionDue.ShouldBeFalse();
        sut.LastSaveFailure.ShouldNotBeNull().Code.ShouldBe("Consent.SaveFailed");
        changes.ShouldBe(1);
    }

    [Fact]
    public void Answer_AWriteThatWorks_KeepsTheFileForTheNextStart()
    {
        // Arrange
        ConsentStore sut = Loaded();

        // Act
        bool written = sut.Answer(allowsCrashReports: true, allowsUsageStatistics: false);

        // Assert
        written.ShouldBeTrue();
        sut.IsDeletedAfterFailedSave.ShouldBeFalse();
        ConsentStore nextStart = Loaded();
        nextStart.IsQuestionDue.ShouldBeFalse();
        nextStart.AllowsCrashReports.ShouldBeTrue();
    }

    [Fact]
    public void Answer_AWriteThatWorksAfterADeletedOne_NoLongerClaimsTheDelete()
    {
        // Arrange
        ConsentStore sut = Loaded();
        _file.WriteFailure = new IOException("the disk is full");
        sut.SetCrashReports(true);
        _file.WriteFailure = null;

        // Act
        sut.SetUsageStatistics(true);

        // Assert
        sut.IsDeletedAfterFailedSave.ShouldBeFalse();
        sut.LastSaveFailure.ShouldBeNull();
    }

    [Fact]
    public void HoldForThisRun_BeforeAnyLoad_ChangesTheAnswerInUseAndLeavesTheFile()
    {
        // Arrange: a later read of the file must not bring back the answer on disk in this run.
        string onDisk = ViewModelBuilder.ConsentJson(crashReports: false, usageStatistics: true);
        _file.Contents = onDisk;
        ConsentStore sut = new(_file, _time, NullLogger<ConsentStore>.Instance);
        int changes = 0;
        sut.Changed += (_, _) => changes++;

        // Act
        sut.HoldForThisRun(allowsCrashReports: true, allowsUsageStatistics: false);

        // Assert
        sut.AllowsCrashReports.ShouldBeTrue();
        sut.AllowsUsageStatistics.ShouldBeFalse();
        changes.ShouldBe(1);
        _file.Contents.ShouldBe(onDisk);
        _file.WriteCount.ShouldBe(0);
    }

    [Fact]
    public void HoldForThisRun_AListenerOfChanged_ReadsTheNewAnswer()
    {
        // Arrange
        ConsentStore sut = Loaded();
        bool? allowedWhenTold = null;
        sut.Changed += (_, _) => allowedWhenTold = sut.AllowsUsageStatistics;

        // Act
        sut.HoldForThisRun(allowsCrashReports: false, allowsUsageStatistics: true);

        // Assert
        allowedWhenTold.ShouldBe(true);
    }

    [Fact]
    public void MarkAsked_AWriteThatFails_DeletesTheFileItCouldNotReplace()
    {
        // Arrange: the app asks only when the file reads as no answer, here an answer to other texts.
        _file.Contents = ViewModelBuilder.ConsentJson(true, true, textVersion: ConsentTexts.Version + 1);
        ConsentStore sut = Loaded();
        _file.WriteFailure = new IOException("the disk is full");

        // Act
        sut.MarkAsked();

        // Assert
        sut.IsDeletedAfterFailedSave.ShouldBeTrue();
        _file.Contents.ShouldBeNull();
    }

    private ConsentStore Loaded(ILogger<ConsentStore>? logger = null)
    {
        ConsentStore store = new(_file, _time, logger ?? NullLogger<ConsentStore>.Instance);
        store.Load();
        return store;
    }
}
