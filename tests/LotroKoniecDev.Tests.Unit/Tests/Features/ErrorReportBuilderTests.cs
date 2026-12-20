using System.Text.Json;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Tests.Shared;
using LotroKoniecDev.Tests.Unit.Shared;

namespace LotroKoniecDev.Tests.Unit.Tests.Features;

/// <summary>The two texts of a report (spec 0020, "What a report holds").</summary>
public sealed class ErrorReportBuilderTests
{
    private static readonly ComputerNames Names = new("Łukasz", @"C:\Users\Łukasz", "SALON-PC", "salon-pc");

    private static readonly Guid EventId = new("0f8fad5b-d9cb-469f-a165-70867728950e");

    private readonly ErrorReportBuilder _sut = new(new ErrorReportScrubber(Names));

    [Fact]
    public void Build_NamesInEveryValueThatCanHoldOne_LeavesNoneInEitherText()
    {
        // Arrange
        const string sentence = @"SALON-PC: Łukasz has no right to 'C:\Users\Łukasz\Games'.";
        ErrorReportException inner = new("System.IO.IOException", sentence, [], []);
        ErrorReportDraft withException = Draft(
            new ErrorReportFailure("launch", "PatchAndPlay.Unexpected", sentence, new ErrorReportException("System.Exception", sentence, [], [inner])),
            logText: $"line 1 {sentence}\nline 2\n");
        ErrorReportDraft withMessage = Draft(new ErrorReportFailure("launch", "GameLaunch.LaunchFailed", sentence));

        // Act
        ErrorReportPayload[] payloads = [_sut.Build(withException, sentence).Value, _sut.Build(withMessage, null).Value];

        // Assert: a Polish letter written as a \u code would hide a leak from this check.
        foreach (string text in payloads.SelectMany(payload => new[] { payload.EventJson, payload.LogText }))
        {
            text.ShouldNotContain("Łukasz", Case.Insensitive);
            text.ShouldNotContain("SALON", Case.Insensitive);
            text.ShouldNotContain(@"\u", Case.Insensitive);
        }

        payloads[0].EventJson.ShouldContain("<machine>: <user> has no right to '%USERPROFILE%");
        payloads[0].LogText.ShouldBe("line 1 <machine>: <user> has no right to '%USERPROFILE%\\Games'.\nline 2\n");
    }

    [Fact]
    public void Build_AnExceptionTypeNamedLikeTheAccount_KeepsTheCodeReadable()
    {
        // Arrange: an account named "System" must not turn System.IO.IOException into <user>.IO.IOException.
        ErrorReportBuilder sut = new(new ErrorReportScrubber(new ComputerNames("System", @"C:\Users\System", "PC-1", "PC-1")));
        ErrorReportException exception = new(
            "System.IO.IOException", "System is busy", [new ErrorReportFrame("System.IO.File", "Open", null, null)], []);

        // Act
        JsonElement sent = Parse(sut.Build(Draft(new ErrorReportFailure("launch", "X", "x", exception)), null));

        // Assert
        JsonElement value = sent.GetProperty("exception").GetProperty("values")[0];
        value.GetProperty("type").GetString().ShouldBe("System.IO.IOException");
        value.GetProperty("value").GetString().ShouldBe("<user> is busy");
        value.GetProperty("stacktrace").GetProperty("frames")[0].GetProperty("module").GetString().ShouldBe("System.IO.File");
    }

    [Fact]
    public void Build_AnyReport_HoldsOnlyTheListedFields()
    {
        // Arrange
        ErrorReportException exception = new("System.Exception", "x", [new ErrorReportFrame("A.B", "C", "D.cs", 4)], []);

        // Act
        JsonElement withException = Parse(_sut.Build(Draft(new ErrorReportFailure("launch", "X", "x", exception)), "a comment"));
        JsonElement withMessage = Parse(_sut.Build(Draft(new ErrorReportFailure("launch", "X", "x")), null));

        // Assert: the privacy policy lists what a report holds, so a new field here changes the policy too.
        PropertyNames(withException).ShouldBe(
            ["event_id", "timestamp", "platform", "level", "release", "environment", "tags", "contexts", "sdk", "exception", "extra"]);
        PropertyNames(withMessage).ShouldBe(
            ["event_id", "timestamp", "platform", "level", "release", "environment", "tags", "contexts", "sdk", "fingerprint", "message"]);
        PropertyNames(withException.GetProperty("contexts")).ShouldBe(["os", "runtime"]);
        withException.GetProperty("sdk").GetProperty("settings").GetProperty("infer_ip").GetString().ShouldBe("never");
    }

    /// <summary>
    /// The whole text, because the privacy policy lists what it holds and the player reads it: a change here is a
    /// change of what the app sends. The draft's time is 10:00 in Poland.
    /// </summary>
    [Fact]
    public void Build_ACrash_GivesExactlyThisText()
    {
        // Arrange
        ErrorReportException inner = new("System.IO.IOException", "the disk is full", [], []);
        ErrorReportException outer = new(
            "System.InvalidOperationException",
            "the save failed",
            [new ErrorReportFrame("LotroKoniecDev.DesktopApp.Store", "Save", "Store.cs", 42), new ErrorReportFrame("System.Threading.Tasks.Task", "Execute", null, null)],
            [inner]);
        ErrorReportDraft draft = Draft(new ErrorReportFailure("crash", "App.Crashed", "the save failed", outer)) with { IsCrash = true };

        // Act
        ErrorReportPayload payload = _sut.Build(draft, "kliknąłem „Graj”").Value;

        // Assert
        payload.EventJson.ShouldBe(
            """
            {
              "event_id": "0f8fad5bd9cb469fa16570867728950e",
              "timestamp": "2026-12-13T09:00:00.000Z",
              "platform": "csharp",
              "level": "fatal",
              "release": "lotro-po-polsku@0.2.1",
              "environment": "production",
              "tags": {
                "step": "crash",
                "code": "App.Crashed"
              },
              "contexts": {
                "os": {
                  "name": "Windows",
                  "version": "10.0.26300.0"
                },
                "runtime": {
                  "name": ".NET",
                  "version": "10.0.1"
                }
              },
              "sdk": {
                "name": "lotro-po-polsku",
                "version": "0.2.1",
                "settings": {
                  "infer_ip": "never"
                }
              },
              "exception": {
                "values": [
                  {
                    "type": "System.IO.IOException",
                    "value": "the disk is full",
                    "mechanism": {
                      "type": "generic",
                      "handled": false
                    }
                  },
                  {
                    "type": "System.InvalidOperationException",
                    "value": "the save failed",
                    "mechanism": {
                      "type": "generic",
                      "handled": false
                    },
                    "stacktrace": {
                      "frames": [
                        {
                          "module": "System.Threading.Tasks.Task",
                          "function": "Execute",
                          "in_app": false
                        },
                        {
                          "module": "LotroKoniecDev.DesktopApp.Store",
                          "function": "Save",
                          "filename": "Store.cs",
                          "lineno": 42,
                          "in_app": true
                        }
                      ]
                    }
                  }
                ]
              },
              "extra": {
                "comment": "kliknąłem „Graj”"
              }
            }
            """.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Build_AFailureWithNoException_GroupsByStepAndCode()
    {
        // Arrange
        ErrorReportFailure failure = new("launch", "GameLaunch.LaunchFailed", @"'D:\LOTRO\LotroLauncher.exe' did not start.");

        // Act
        JsonElement sent = Parse(_sut.Build(Draft(failure), null));

        // Assert
        sent.GetProperty("fingerprint").EnumerateArray().Select(part => part.GetString()).ShouldBe(["launch", "GameLaunch.LaunchFailed"]);
        sent.GetProperty("message").GetProperty("formatted").GetString().ShouldBe(failure.Message);
        sent.GetProperty("tags").GetProperty("step").GetString().ShouldBe("launch");
        sent.GetProperty("tags").GetProperty("code").GetString().ShouldBe("GameLaunch.LaunchFailed");
    }

    [Theory]
    [InlineData("0.2.1", "production")]
    [InlineData("0.0.0", "development")]
    public void Build_TheAppsVersion_SetsTheReleaseAndTheEnvironment(string version, string environment)
    {
        // Arrange
        ErrorReportDraft draft = Draft(new ErrorReportFailure("launch", "X", "x")) with
        {
            Versions = new ErrorReportVersions(version, "10.0.26300.0", "10.0.1")
        };

        // Act
        JsonElement sent = Parse(_sut.Build(draft, null));

        // Assert
        sent.GetProperty("release").GetString().ShouldBe($"lotro-po-polsku@{version}");
        sent.GetProperty("environment").GetString().ShouldBe(environment);
        sent.GetProperty("contexts").GetProperty("os").GetProperty("version").GetString().ShouldBe("10.0.26300.0");
        sent.GetProperty("contexts").GetProperty("runtime").GetProperty("version").GetString().ShouldBe("10.0.1");
    }

    [Theory]
    [InlineData(true, "fatal", false)]
    [InlineData(false, "error", true)]
    public void Build_ACrashOrAFailure_SetsTheLevelAndWhetherItWasHandled(bool isCrash, string level, bool handled)
    {
        // Arrange
        ErrorReportDraft draft = Draft(new ErrorReportFailure("crash", "App.Crashed", "x", new ErrorReportException("T", "x", [], []))) with
        {
            IsCrash = isCrash
        };

        // Act
        JsonElement sent = Parse(_sut.Build(draft, null));

        // Assert
        sent.GetProperty("level").GetString().ShouldBe(level);
        sent.GetProperty("exception").GetProperty("values")[0].GetProperty("mechanism").GetProperty("handled").GetBoolean().ShouldBe(handled);
    }

    [Fact]
    public void Build_AnExceptionWithInnerOnes_PutsTheOuterOneLastAndTheOldestCallFirst()
    {
        // Arrange
        ErrorReportException inner = new("Inner", "i", [], []);
        ErrorReportException outer = new(
            "Outer",
            "o",
            [new ErrorReportFrame("LotroKoniecDev.App", "Newest", null, null), new ErrorReportFrame("System.Task", "Oldest", null, null)],
            [inner]);

        // Act
        JsonElement sent = Parse(_sut.Build(Draft(new ErrorReportFailure("crash", "App.Crashed", "o", outer)), null));

        // Assert
        JsonElement values = sent.GetProperty("exception").GetProperty("values");
        values.EnumerateArray().Select(value => value.GetProperty("type").GetString()).ShouldBe(["Inner", "Outer"]);
        JsonElement frames = values[1].GetProperty("stacktrace").GetProperty("frames");
        frames.EnumerateArray().Select(frame => frame.GetProperty("function").GetString()).ShouldBe(["Oldest", "Newest"]);
        frames.EnumerateArray().Select(frame => frame.GetProperty("in_app").GetBoolean()).ShouldBe([false, true]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1000)]
    public void Build_ACommentWithinTheLimit_IsAccepted(int length)
    {
        _sut.Build(Draft(new ErrorReportFailure("launch", "X", "x")), new string('a', length)).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void Build_ACommentOverTheLimit_IsRefused()
    {
        // Act
        Result<ErrorReportPayload> result = _sut.Build(Draft(new ErrorReportFailure("launch", "X", "x")), new string('a', 1001));

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(DomainErrors.ErrorReport.CommentTooLongCode);
    }

    [Fact]
    public void Build_ACommentAroundWhichThePlayerLeftSpaces_IsSentWithoutThem()
    {
        // Act
        JsonElement sent = Parse(_sut.Build(Draft(new ErrorReportFailure("launch", "X", "x")), "  „Graj” nie działa \n"));

        // Assert
        sent.GetProperty("extra").GetProperty("comment").GetString().ShouldBe("„Graj” nie działa");
    }

    [Fact]
    public void Build_ScrubbingMakesTheLogLonger_StaysWithinTheByteLimit()
    {
        // Arrange: a one-letter account name grows six times when it becomes <user>.
        ErrorReportBuilder sut = new(new ErrorReportScrubber(new ComputerNames("a", @"C:\Users\a", "PC-1", "PC-1")));
        string log = string.Concat(Enumerable.Repeat(string.Concat(Enumerable.Repeat("a ", 640)) + "\n", 200));

        // Act
        ErrorReportPayload payload = sut.Build(Draft(new ErrorReportFailure("launch", "X", "x"), log), null).Value;

        // Assert
        payload.LogText.ShouldEndWith("<user> \n");
        System.Text.Encoding.UTF8.GetByteCount(payload.LogText).ShouldBeLessThanOrEqualTo(DesktopLogTail.MaxBytes);
    }

    [Theory]
    [MemberData(nameof(NaughtyStringCases.All), MemberType = typeof(NaughtyStringCases))]
    [InlineData("a NUL \0 in the middle")]
    [InlineData("a line separator \u2028 and a paragraph separator \u2029")]
    [InlineData("Windows \r\n and old Mac \r line ends")]
    public void Build_HostileTextInEveryPlaceItCanComeFrom_StillGivesValidJson(string text)
    {
        // Arrange: the player types the comment, and the log quotes lines of a file the player chose.
        ErrorReportException exception = new("System.Exception", text, [], []);
        string comment = text.Length > ErrorReportBuilder.MaxCommentLength ? text[..ErrorReportBuilder.MaxCommentLength] : text;

        // Act
        ErrorReportPayload withException = _sut.Build(Draft(new ErrorReportFailure("launch", "X", text, exception), text), comment).Value;
        ErrorReportPayload withMessage = _sut.Build(Draft(new ErrorReportFailure("launch", "X", text), text), comment).Value;

        // Assert
        Parse(Result.Success(withException)).TryGetProperty("exception", out _).ShouldBeTrue();
        Parse(Result.Success(withMessage)).GetProperty("message").GetProperty("formatted").ValueKind.ShouldBe(JsonValueKind.String);
        System.Text.Encoding.UTF8.GetByteCount(withException.LogText).ShouldBeLessThanOrEqualTo(DesktopLogTail.MaxBytes);
    }

    [Fact]
    public void Build_HalfAnEmojiInEveryPlace_StillGivesValidJson()
    {
        // Arrange: built here, because xUnit replaces half an emoji in a theory row.
        const string emoji = "🗡";
        string text = $"{emoji[1]} a broken line of a file {emoji[0]}";
        ErrorReportException exception = new("System.Exception", text, [], []);

        // Act
        ErrorReportPayload payload = _sut.Build(Draft(new ErrorReportFailure("launch", "X", text, exception), text), text).Value;

        // Assert
        JsonElement sent = Parse(Result.Success(payload));
        sent.GetProperty("extra").GetProperty("comment").GetString().ShouldNotBeNull().ShouldContain("a broken line of a file");
        payload.LogText.ShouldContain("a broken line of a file");
    }

    [Fact]
    public void ReportNumber_AnyPayload_IsTheIdTheEventCarries()
    {
        // Act
        ErrorReportPayload payload = _sut.Build(Draft(new ErrorReportFailure("launch", "X", "x")), null).Value;

        // Assert
        payload.ReportNumber.ShouldBe("0f8fad5bd9cb469fa16570867728950e");
        Parse(Result.Success(payload)).GetProperty("event_id").GetString().ShouldBe(payload.ReportNumber);
    }

    [Fact]
    public void Build_ACrashSentWithTheConsent_TagsItAsSentAutomatically()
    {
        // Arrange
        ErrorReportDraft automatic = Draft(new ErrorReportFailure("crash", "App.Crashed", "x")) with { IsSentAutomatically = true };

        // Act
        JsonElement tags = Parse(_sut.Build(automatic, null)).GetProperty("tags");

        // Assert
        PropertyNames(tags).ShouldBe(["step", "code", "send"]);
        tags.GetProperty("send").GetString().ShouldBe("auto");
    }

    [Fact]
    public void Build_AReportOfAClick_HasNoSendTag()
    {
        // Act: a report with no send tag was sent by a click (spec 0021).
        JsonElement tags = Parse(_sut.Build(Draft(new ErrorReportFailure("crash", "App.Crashed", "x")), null)).GetProperty("tags");

        // Assert
        PropertyNames(tags).ShouldBe(["step", "code"]);
    }

    public static TheoryData<string> RealInstallerLogs() =>
    [
        FailedInstallerLogs.BackupFailed,
        FailedInstallerLogs.CopyFailed,
        FailedInstallerLogs.Shortcuts
    ];

    [Theory]
    [MemberData(nameof(RealInstallerLogs))]
    public void Build_ARealLogOfTheInstaller_LeavesNoNameInEitherText(string installerLog)
    {
        // Arrange: a name with Polish letters and a space, which Windows also writes as a short 8.3 name (#1723).
        ErrorReportBuilder sut = new(new ErrorReportScrubber(new ComputerNames(
            FailedInstallerLogs.AccountName, FailedInstallerLogs.ProfilePath, FailedInstallerLogs.MachineName, "salon-pc")));
        ErrorReportDraft draft = InstallerDraft(installerLog);

        // Act
        ErrorReportPayload payload = sut.Build(draft, null).Value;

        // Assert
        foreach (string text in new[] { payload.EventJson, payload.LogText })
        {
            text.ShouldNotContain("Łukasz", Case.Insensitive);
            text.ShouldNotContain("Kowalski", Case.Insensitive);
            text.ShouldNotContain("UKASZK", Case.Insensitive);
            text.ShouldNotContain("SALON", Case.Insensitive);
        }
    }

    [Fact]
    public void Build_TheLogOfAFailedCopy_KeepsItsCauseAndItsFirstLine()
    {
        // Arrange
        ErrorReportBuilder sut = new(new ErrorReportScrubber(new ComputerNames(
            FailedInstallerLogs.AccountName, FailedInstallerLogs.ProfilePath, FailedInstallerLogs.MachineName, "salon-pc")));

        // Act
        ErrorReportPayload payload = sut.Build(InstallerDraft(FailedInstallerLogs.CopyFailed), null).Value;

        // Assert: the whole log of one attempt, 162 lines, with the file Setup could not replace.
        payload.LogText.ShouldStartWith("2026-12-20 21:05:27.415   Log opened. (Time zone: UTC+01:00)\r\n");
        payload.LogText.ShouldContain(@"%USERPROFILE%\AppData\Local\Programs\LotroPoPolsku\LICENSE" + "\r\n"
            + "                          \r\n"
            + "                          Wystąpił błąd podczas próby zamiany istniejącego pliku:");
        payload.LogText.ShouldContain(@"Created temporary directory: C:\Users\<user>\AppData\Local\Temp\is-IO2ED5LYFW.tmp");
        payload.LogText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length.ShouldBe(162);
    }

    [Theory]
    [InlineData(DesktopLogTail.MaxLines, 200)]
    [InlineData(DesktopLogTail.AllLines, 301)]
    public void Build_ALogOfMoreThan200Lines_KeepsTheLinesTheDraftAsksFor(int maxLogLines, int expectedLines)
    {
        // Arrange: a restore that cannot put files back logs a line per file per try, after the line that says why.
        string log = "Installing the file.\r\n" + string.Concat(Enumerable.Repeat("Could not put back LICENSE (try 1 of 20).\r\n", 300));
        ErrorReportDraft draft = Draft(new ErrorReportFailure("update the app", "AppUpdate.InstallerFailed", "x"), log) with { MaxLogLines = maxLogLines };

        // Act
        ErrorReportPayload payload = _sut.Build(draft, null).Value;

        // Assert
        payload.LogText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length.ShouldBe(expectedLines);
    }

    [Fact]
    public void Build_ADraftOfTheAppsLog_NamesTheAttachmentAfterTheAppsLog()
    {
        // Act
        ErrorReportPayload payload = _sut.Build(Draft(new ErrorReportFailure("launch", "X", "x")), null).Value;

        // Assert
        payload.AttachmentFileName.ShouldBe("LotroPoPolsku.log");
    }

    [Fact]
    public void Build_ADraftOfTheInstallersLog_NamesTheAttachmentAfterTheInstallersLog()
    {
        // Act
        ErrorReportPayload payload = _sut.Build(InstallerDraft("line 1\r\n"), null).Value;

        // Assert
        payload.AttachmentFileName.ShouldBe("update-install.log");
    }

    private static ErrorReportDraft InstallerDraft(string installerLog) =>
        Draft(
            new ErrorReportFailure("update the app", "AppUpdate.InstallerFailed", "The installer ended with exit code 5. Version 0.5.0 was not installed."),
            installerLog) with
        {
            AttachmentFileName = "update-install.log",
            MaxLogLines = DesktopLogTail.AllLines
        };

    private static ErrorReportDraft Draft(ErrorReportFailure failure, string logText = "line 1\n") =>
        new(
            EventId,
            failure,
            new DateTimeOffset(2026, 12, 13, 10, 0, 0, TimeSpan.FromHours(1)),
            IsCrash: false,
            new ErrorReportVersions("0.2.1", "10.0.26300.0", "10.0.1"),
            logText);

    private static JsonElement Parse(Result<ErrorReportPayload> payload) =>
        JsonDocument.Parse(payload.Value.EventJson).RootElement;

    private static List<string> PropertyNames(JsonElement element) =>
        element.EnumerateObject().Select(property => property.Name).ToList();
}
