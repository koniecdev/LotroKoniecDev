using System.ComponentModel;
using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.GameFolderAccess;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Infrastructure.Windows.GameFolderAccess;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>
/// The held game file and the real <c>icacls</c> against the real filesystem (#1707). No test shows the admin
/// prompt: a folder the test made needs no admin rights, so the same arguments run without the verb.
/// </summary>
public sealed class GameFolderGrantorTests : IDisposable
{
    private static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"lotro-grantor-tests-{Guid.NewGuid():N}");
    private readonly GameFolderGrantor _sut = new();

    private string GameFolder => Path.Combine(_root, "Games", "LOTRO");

    private string GameFile => Path.Combine(GameFolder, "client_local_English.dat");

    private string Launcher => Path.Combine(GameFolder, "LotroLauncher.exe");

    private string SubFolderFile => Path.Combine(GameFolder, "backup", "client_gamelogic.dat");

    public void Dispose()
    {
        foreach (string junction in new[] { Path.Combine(_root, "link"), Path.Combine(GameFolder, "link") })
        {
            if (Directory.Exists(junction))
            {
                Directory.Delete(junction);
            }
        }

        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Hold_AGameFolder_ReadsItsFacts()
    {
        // Act
        using IHeldGameFile held = _sut.Hold(GameFile).Value;

        // Assert
        held.Facts.GameFilePath.ShouldBe(GameFile, StringCompareShould.IgnoreCase);
        held.Facts.Folder.ShouldBe(GameFolder, StringCompareShould.IgnoreCase);
        held.Facts.WindowsFolder.ShouldBe(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        held.Facts.HasLauncher.ShouldBeTrue();
    }

    [Fact]
    public void Hold_AFolderWithNoLauncher_SaysSo()
    {
        // Arrange
        File.Delete(Launcher);

        // Act
        using IHeldGameFile held = _sut.Hold(GameFile).Value;

        // Assert
        held.Facts.HasLauncher.ShouldBeFalse();
    }

    [Fact]
    public void Hold_ASavedFolderThatIsAJunction_NamesTheFolderBehindIt()
    {
        // Arrange: the guard must judge the folder that gets the rights, not the link a program can point anywhere.
        string junction = Path.Combine(_root, "link");
        RunTool("cmd.exe", $"/c mklink /J \"{junction}\" \"{GameFolder}\"");

        // Act
        using IHeldGameFile held = _sut.Hold(Path.Combine(junction, "client_local_English.dat")).Value;

        // Assert
        held.Facts.Folder.ShouldBe(GameFolder, StringCompareShould.IgnoreCase);
    }

    [Fact]
    public void Hold_AFolderWithFoldersInside_ListsThemAllButNothingBehindALink()
    {
        // Arrange
        string junction = Path.Combine(GameFolder, "link");
        Directory.CreateDirectory(Path.Combine(_root, "outside", "deep"));
        RunTool("cmd.exe", $"/c mklink /J \"{junction}\" \"{Path.Combine(_root, "outside")}\"");

        // Act
        using IHeldGameFile held = _sut.Hold(GameFile).Value;

        // Assert: the link is one entry, and the guard refuses a folder that holds one.
        held.Facts.Subfolders.Select(folder => folder.ToUpperInvariant())
            .ShouldBe([Path.GetDirectoryName(SubFolderFile)!.ToUpperInvariant(), junction.ToUpperInvariant()], ignoreOrder: true);
        held.Facts.HoldsALink.ShouldBeTrue();
    }

    [Fact]
    public void Hold_AFolderWithNoLink_SaysSo()
    {
        // Act
        using IHeldGameFile held = _sut.Hold(GameFile).Value;

        // Assert
        held.Facts.HoldsALink.ShouldBeFalse();
    }

    [Fact]
    public void Hold_AFolderInsideThatThePlayerOwns_IsNotOwnedByAdministrators()
    {
        // Arrange: in an elevated run the game folder belongs to Administrators, and only this folder decides.
        DirectoryInfo inside = new(Path.GetDirectoryName(SubFolderFile)!);
        DirectorySecurity security = inside.GetAccessControl(AccessControlSections.Owner);
        security.SetOwner(WindowsIdentity.GetCurrent().User!);
        inside.SetAccessControl(security);

        // Act
        using IHeldGameFile held = _sut.Hold(GameFile).Value;

        // Assert
        held.Facts.IsOwnedByAdministrators.ShouldBeFalse();
    }

    [Fact]
    public void Hold_AFolderThePlayerOwns_IsNotOwnedByAdministrators()
    {
        // Arrange: an elevated run makes folders that belong to Administrators, so the owner is set here.
        DirectoryInfo folder = new(GameFolder);
        DirectorySecurity security = folder.GetAccessControl(AccessControlSections.Owner);
        security.SetOwner(WindowsIdentity.GetCurrent().User!);
        folder.SetAccessControl(security);

        // Act
        using IHeldGameFile held = _sut.Hold(GameFile).Value;

        // Assert
        held.Facts.IsOwnedByAdministrators.ShouldBeFalse();
    }

    [Fact]
    public void Hold_AFileInTheWindowsFolder_IsOwnedByAdministrators()
    {
        // Act: TrustedInstaller owns this folder, as it owns Program Files, and it has no folders inside.
        using IHeldGameFile held = _sut.Hold(Path.Combine(Environment.SystemDirectory, "drivers", "etc", "hosts")).Value;

        // Assert
        held.Facts.IsOwnedByAdministrators.ShouldBeTrue();
    }

    [Theory]
    [InlineData("Games")]
    [InlineData(@"Games\LOTRO")]
    [InlineData(@"Games\LOTRO\client_local_English.dat")]
    public void Hold_WhileHeld_NeitherTheFileNorAFolderAboveItCanBeRenamed(string relativePath)
    {
        // Arrange: a swapped folder would get the rights the player gave to the game's.
        string path = Path.Combine(_root, relativePath);
        using IHeldGameFile held = _sut.Hold(GameFile).Value;

        // Act + Assert
        Should.Throw<IOException>(() => Directory.Move(path, path + ".old"));
    }

    [Fact]
    public void Hold_WhileHeld_OthersCanStillWriteTheGameFile()
    {
        // Arrange
        using IHeldGameFile held = _sut.Hold(GameFile).Value;

        // Act: the write check after the grant opens the file the same way.
        using FileStream second = new(GameFile, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);

        // Assert
        second.CanWrite.ShouldBeTrue();
    }

    [Fact]
    public void Dispose_AHeldGameFile_ReleasesIt()
    {
        // Arrange
        IHeldGameFile held = _sut.Hold(GameFile).Value;

        // Act
        held.Dispose();

        // Assert
        Directory.Move(GameFolder, GameFolder + ".old");
        Directory.Move(GameFolder + ".old", GameFolder);
    }

    [Fact]
    public void Hold_AMissingGameFile_IsAFailure()
    {
        // Act
        Result<IHeldGameFile> held = _sut.Hold(Path.Combine(_root, "nothing", "client_local_English.dat"));

        // Assert
        held.Error.Code.ShouldBe(DomainErrors.GameFolderAccess.GameFileUnreadableCode);
    }

    [Theory]
    [InlineData(GameFolderGrantScope.WholeFolder, "\"C:\\Games\\LOTRO\" /grant *S-1-5-32-545:(OI)(CI)M")]
    [InlineData(GameFolderGrantScope.GameFileOnly, "\"C:\\Games\\LOTRO\\client_local_English.dat\" /grant *S-1-5-32-545:M")]
    public void CreateStartInfo_AChoice_StartsWindowsOwnToolAsAdministratorWithExactlyThoseArguments(
        GameFolderGrantScope scope, string expectedArguments)
    {
        // Arrange
        GameFolderFacts facts = new(@"C:\Games\LOTRO\client_local_English.dat", @"C:\Windows", true, true, false, []);

        // Act
        ProcessStartInfo startInfo = GameFolderGrantor.CreateStartInfo(facts, scope);

        // Assert
        startInfo.FileName.ShouldBe(Path.Combine(Environment.SystemDirectory, "icacls.exe"));
        startInfo.Arguments.ShouldBe(expectedArguments);
        startInfo.WorkingDirectory.ShouldBe(Environment.SystemDirectory);
        startInfo.Verb.ShouldBe("runas");
        startInfo.UseShellExecute.ShouldBeTrue();
    }

    [Fact]
    public async Task GrantAsync_TheWholeFolder_OpensEveryFileAndEveryNewOne()
    {
        // Arrange
        GameFolderGrantor sut = new(StartWithoutThePrompt);
        using IHeldGameFile held = sut.Hold(GameFile).Value;

        // Act
        Result<int> exitCode = await held.GrantAsync(GameFolderGrantScope.WholeFolder, CancellationToken.None);

        // Assert: the launcher makes a deleted game file again, and that new file must have the rights too.
        string newFile = Path.Combine(GameFolder, "client_local_English.dat.new");
        File.WriteAllText(newFile, "made after the grant");
        exitCode.Value.ShouldBe(0);
        new[] { GameFolder, GameFile, Launcher, SubFolderFile, newFile }.ShouldAllBe(path => UsersCanModify(path));
    }

    [Fact]
    public async Task GrantAsync_TheGameFileOnly_OpensNothingElse()
    {
        // Arrange
        GameFolderGrantor sut = new(StartWithoutThePrompt);
        using IHeldGameFile held = sut.Hold(GameFile).Value;

        // Act
        Result<int> exitCode = await held.GrantAsync(GameFolderGrantScope.GameFileOnly, CancellationToken.None);

        // Assert
        exitCode.Value.ShouldBe(0);
        UsersCanModify(GameFile).ShouldBeTrue();
        new[] { GameFolder, Launcher, SubFolderFile }.ShouldAllBe(path => !UsersCanModify(path));
    }

    [Theory]
    [InlineData(1223, DomainErrors.GameFolderAccess.PromptDeclinedCode)]
    [InlineData(2, DomainErrors.GameFolderAccess.ToolNotStartedCode)]
    [InlineData(1260, DomainErrors.GameFolderAccess.ToolNotStartedCode)]
    public async Task GrantAsync_WindowsDoesNotStartTheTool_IsTheMatchingFailure(int win32Error, string expectedCode)
    {
        // Arrange: 1223 is the "No" at the admin prompt, and 1260 is a policy that blocks the program.
        GameFolderGrantor sut = new(_ => throw new Win32Exception(win32Error));
        using IHeldGameFile held = sut.Hold(GameFile).Value;

        // Act
        Result<int> exitCode = await held.GrantAsync(GameFolderGrantScope.WholeFolder, CancellationToken.None);

        // Assert
        exitCode.Error.Code.ShouldBe(expectedCode);
    }

    [Fact]
    public async Task GrantAsync_WindowsStartsNoProcess_IsAFailure()
    {
        // Arrange
        GameFolderGrantor sut = new(_ => null);
        using IHeldGameFile held = sut.Hold(GameFile).Value;

        // Act
        Result<int> exitCode = await held.GrantAsync(GameFolderGrantScope.WholeFolder, CancellationToken.None);

        // Assert
        exitCode.Error.Code.ShouldBe(DomainErrors.GameFolderAccess.ToolNotStartedCode);
    }

    public GameFolderGrantorTests()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SubFolderFile)!);
        File.WriteAllText(GameFile, "texts");
        File.WriteAllText(Launcher, "launcher");
        File.WriteAllText(SubFolderFile, "logic");
    }

    private static Process? StartWithoutThePrompt(ProcessStartInfo startInfo)
    {
        startInfo.Verb = string.Empty;
        startInfo.UseShellExecute = false;
        startInfo.CreateNoWindow = true;
        return Process.Start(startInfo);
    }

    private static bool UsersCanModify(string path)
    {
        FileSystemSecurity security = Directory.Exists(path)
            ? new DirectoryInfo(path).GetAccessControl(AccessControlSections.Access)
            : new FileInfo(path).GetAccessControl(AccessControlSections.Access);
        return security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .OfType<FileSystemAccessRule>()
            .Any(rule => rule.IdentityReference.Equals(Users)
                         && rule.AccessControlType == AccessControlType.Allow
                         && rule.FileSystemRights.HasFlag(FileSystemRights.Modify));
    }

    private static void RunTool(string tool, string arguments)
    {
        using Process process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, tool), arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true
        })!;
        process.WaitForExit();
        process.ExitCode.ShouldBe(0);
    }
}
