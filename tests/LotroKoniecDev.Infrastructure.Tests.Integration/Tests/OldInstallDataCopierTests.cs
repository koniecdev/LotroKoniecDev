using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Infrastructure.Storage;

namespace LotroKoniecDev.Infrastructure.Tests.Integration.Tests;

/// <summary>The files a player keeps when their app moves out of Program Files, against the real filesystem (#1707).</summary>
public sealed class OldInstallDataCopierTests : IDisposable
{
    private const string GameKey = "49a77c2ce24f787d";

    private const string OtherGameKey = "f3e46b503675d9c7";

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"lotro-old-install-tests-{Guid.NewGuid():N}");
    private readonly OldInstallDataCopier _sut;

    private string OldData => Path.Combine(_root, "old", "data");

    private string NewData => Path.Combine(_root, "new", "data");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void CopyMissing_AFirstStart_BringsTheSettingsAndEveryGamesFiles()
    {
        // Arrange
        Write(OldData, "config.json", "the settings");
        Write(OldData, Path.Combine("games", GameKey, "polish.txt.ledger"), "the ledger");
        Write(OldData, Path.Combine("games", GameKey, "last_known_game_version.txt"), "the version");
        Write(OldData, Path.Combine("games", OtherGameKey, "polish.txt.ledger"), "another ledger");

        // Act
        Result<int> copied = _sut.CopyMissing();

        // Assert
        copied.Value.ShouldBe(3);
        Read("config.json").ShouldBe("the settings");
        Read(Path.Combine("games", GameKey, "polish.txt.ledger")).ShouldBe("the ledger");
        Read(Path.Combine("games", GameKey, "last_known_game_version.txt")).ShouldBe("the version");
        Read(Path.Combine("games", OtherGameKey, "polish.txt.ledger")).ShouldBe("another ledger");
    }

    [Fact]
    public void CopyMissing_AFirstStart_LeavesTheLogTheCrashReportAndTheDownloadBehind()
    {
        // Arrange
        Write(OldData, "LotroPoPolsku.log", "old lines");
        Write(OldData, "crash-report.json", "{}");
        Write(OldData, Path.Combine("download", "polish.txt"), "a download the next run makes again");

        // Act
        Result<int> copied = _sut.CopyMissing();

        // Assert
        copied.Value.ShouldBe(0);
        Directory.Exists(NewData).ShouldBeFalse();
    }

    [Fact]
    public void CopyMissing_FilesTheNewAppAlreadyHas_StayAsTheyAre()
    {
        // Arrange: a later start. The old ledger would judge today's rows by what the old app wrote.
        Write(OldData, "config.json", "old settings");
        Write(OldData, Path.Combine("games", GameKey, "polish.txt.ledger"), "old ledger");
        Write(NewData, "config.json", "new settings");
        Write(NewData, Path.Combine("games", GameKey, "polish.txt.ledger"), "new ledger");

        // Act
        Result<int> copied = _sut.CopyMissing();

        // Assert
        copied.Value.ShouldBe(0);
        Read("config.json").ShouldBe("new settings");
        Read(Path.Combine("games", GameKey, "polish.txt.ledger")).ShouldBe("new ledger");
    }

    [Fact]
    public void CopyMissing_TheSettingsWereSavedAfterAFailedCopy_StillBringsTheLedger()
    {
        // Arrange: the first copy failed, and the player then saved fresh settings.
        Write(OldData, "config.json", "old settings");
        Write(OldData, Path.Combine("games", GameKey, "polish.txt.ledger"), "the ledger");
        Write(NewData, "config.json", "new settings");

        // Act
        Result<int> copied = _sut.CopyMissing();

        // Assert
        copied.Value.ShouldBe(1);
        Read("config.json").ShouldBe("new settings");
        Read(Path.Combine("games", GameKey, "polish.txt.ledger")).ShouldBe("the ledger");
    }

    [Fact]
    public void CopyMissing_ACopyThatWasCutShort_StartsThatFolderAgain()
    {
        // Arrange: the app ended in the middle, so half a ledger sits in the unfinished folder.
        Write(OldData, Path.Combine("games", GameKey, "polish.txt.ledger"), "the whole ledger");
        Write(NewData, Path.Combine("games", $"{GameKey}.copying", "polish.txt.ledger"), "the whole l");

        // Act
        Result<int> copied = _sut.CopyMissing();

        // Assert
        copied.Value.ShouldBe(1);
        Read(Path.Combine("games", GameKey, "polish.txt.ledger")).ShouldBe("the whole ledger");
        Directory.Exists(Path.Combine(NewData, "games", $"{GameKey}.copying")).ShouldBeFalse();
    }

    [Fact]
    public void CopyMissing_OneGameCannotBeCopied_FailsButStillBringsTheRest()
    {
        // Arrange: a file sits where the first game's unfinished folder goes, so its copy fails on every OS.
        Write(OldData, "config.json", "the settings");
        Write(OldData, Path.Combine("games", GameKey, "polish.txt.ledger"), "the ledger");
        Write(OldData, Path.Combine("games", OtherGameKey, "polish.txt.ledger"), "another ledger");
        Write(NewData, Path.Combine("games", $"{GameKey}.copying"), "in the way");

        // Act
        Result<int> copied = _sut.CopyMissing();

        // Assert
        copied.Error.Code.ShouldBe(DomainErrors.OldInstallData.NotCopiedCode);
        copied.Error.Message.ShouldContain(GameKey);
        Directory.Exists(Path.Combine(NewData, "games", GameKey)).ShouldBeFalse();
        Read("config.json").ShouldBe("the settings");
        Read(Path.Combine("games", OtherGameKey, "polish.txt.ledger")).ShouldBe("another ledger");
    }

    [Fact]
    public void CopyMissing_NoOlderInstall_CopiesNothingAndMakesNoFolder()
    {
        // Act
        Result<int> copied = _sut.CopyMissing();

        // Assert
        copied.Value.ShouldBe(0);
        Directory.Exists(NewData).ShouldBeFalse();
    }

    public OldInstallDataCopierTests()
    {
        _sut = new OldInstallDataCopier(OldData, NewData);
    }

    private string Read(string relativePath) => File.ReadAllText(Path.Combine(NewData, relativePath));

    private static void Write(string folder, string relativePath, string content)
    {
        string path = Path.Combine(folder, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }
}
