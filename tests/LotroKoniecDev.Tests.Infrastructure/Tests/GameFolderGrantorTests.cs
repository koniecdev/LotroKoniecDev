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

    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    private static readonly FileSystemAccessRule NobodyLists = new(
        WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"lotro-grantor-tests-{Guid.NewGuid():N}");
    private readonly GameFolderGrantor _sut = new();

    private string GameFolder => Path.Combine(_root, "Games", "LOTRO");

    private string GameFile => Path.Combine(GameFolder, "client_local_English.dat");

    private string Launcher => Path.Combine(GameFolder, "LotroLauncher.exe");

    private string SubFolderFile => Path.Combine(GameFolder, "backup", "client_gamelogic.dat");

    public void Dispose()
    {
        DirectoryInfo inside = new(Path.GetDirectoryName(SubFolderFile)!);
        if (inside.Exists)
        {
            DirectorySecurity security = inside.GetAccessControl();
            security.RemoveAccessRule(NobodyLists);
            inside.SetAccessControl(security);
        }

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
    public void ReadTree_FoldersThreeLevelsDeep_ListsEveryOne()
    {
        // Arrange
        string deep = Path.Combine(GameFolder, "raw", "en", "logo");
        Directory.CreateDirectory(deep);
        using IHeldGameFile held = _sut.Hold(GameFile).Value;

        // Act
        GameFolderTree tree = held.ReadTree().Value;

        // Assert: a grant of the whole folder reaches every level.
        Upper(tree.Subfolders).ShouldBe(
            Upper([Path.GetDirectoryName(SubFolderFile)!, Path.Combine(GameFolder, "raw"), Path.Combine(GameFolder, "raw", "en"), deep]),
            ignoreOrder: true);
        tree.HoldsALink.ShouldBeFalse();
    }

    [Fact]
    public void ReadTree_AHiddenSystemFolderInside_ListsIt()
    {
        // Arrange
        DirectoryInfo hidden = Directory.CreateDirectory(Path.Combine(GameFolder, "hidden"));
        hidden.Attributes |= FileAttributes.Hidden | FileAttributes.System;
        using IHeldGameFile held = _sut.Hold(GameFile).Value;

        // Act
        GameFolderTree tree = held.ReadTree().Value;

        // Assert
        Upper(tree.Subfolders).ShouldContain(hidden.FullName.ToUpperInvariant());
    }

    [Fact]
    public void ReadTree_ALinkInside_ListsItButNothingBehindIt()
    {
        // Arrange: a link that points up would make a walk into it never end.
        string junction = Path.Combine(GameFolder, "link");
        RunTool("cmd.exe", $"/c mklink /J \"{junction}\" \"{_root}\"");
        using IHeldGameFile held = _sut.Hold(GameFile).Value;

        // Act
        GameFolderTree tree = held.ReadTree().Value;

        // Assert
        Upper(tree.Subfolders).ShouldBe(Upper([Path.GetDirectoryName(SubFolderFile)!, junction]), ignoreOrder: true);
        tree.HoldsALink.ShouldBeTrue();
    }

    [Fact]
    public void ReadTree_AFolderInsideThatCannotBeListed_IsAFailure()
    {
        // Arrange: nothing unseen may get the grant.
        DirectoryInfo inside = new(Path.GetDirectoryName(SubFolderFile)!);
        DirectorySecurity security = inside.GetAccessControl();
        security.AddAccessRule(NobodyLists);
        inside.SetAccessControl(security);
        using IHeldGameFile held = _sut.Hold(GameFile).Value;

        // Act
        Result<GameFolderTree> tree = held.ReadTree();

        // Assert
        tree.Error.Code.ShouldBe(DomainErrors.GameFolderAccess.TreeUnreadableCode);
    }

    [Fact]
    public void ReadTree_EveryFolderOwnedByAdministrators_SaysSoAfterAskingForEachOne()
    {
        // Arrange: only an administrator could give a test folder Administrators as its owner, so the read is replaced.
        List<string> asked = [];
        GameFolderGrantor sut = new(StartWithoutThePrompt, folder =>
        {
            asked.Add(folder.ToUpperInvariant());
            return Administrators;
        });
        using IHeldGameFile held = sut.Hold(GameFile).Value;

        // Act
        GameFolderTree tree = held.ReadTree().Value;

        // Assert
        tree.IsOwnedByAdministrators.ShouldBeTrue();
        asked.ShouldBe(Upper([GameFolder, Path.GetDirectoryName(SubFolderFile)!]), ignoreOrder: true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadTree_OneFolderSomeoneElseOwns_IsNotOwnedByAdministrators(bool isTheGameFolder)
    {
        // Arrange
        string otherOwners = (isTheGameFolder ? GameFolder : Path.GetDirectoryName(SubFolderFile)!).ToUpperInvariant();
        GameFolderGrantor sut = new(StartWithoutThePrompt, folder =>
            folder.ToUpperInvariant() == otherOwners ? WindowsIdentity.GetCurrent().User : Administrators);
        using IHeldGameFile held = sut.Hold(GameFile).Value;

        // Act
        GameFolderTree tree = held.ReadTree().Value;

        // Assert
        tree.IsOwnedByAdministrators.ShouldBeFalse();
    }

    [Fact]
    public void ReadTree_AnOwnerThatCannotBeRead_IsAFailure()
    {
        // Arrange
        GameFolderGrantor sut = new(StartWithoutThePrompt, _ => throw new UnauthorizedAccessException("denied"));
        using IHeldGameFile held = sut.Hold(GameFile).Value;

        // Act
        Result<GameFolderTree> tree = held.ReadTree();

        // Assert
        tree.Error.Code.ShouldBe(DomainErrors.GameFolderAccess.TreeUnreadableCode);
    }

    [Fact]
    public void ReadTree_AFolderOfTrustedInstaller_IsOwnedByAdministrators()
    {
        // Arrange: the real owner read; TrustedInstaller owns this folder, as it owns Program Files.
        using IHeldGameFile held = _sut.Hold(Path.Combine(Environment.SystemDirectory, "drivers", "etc", "hosts")).Value;

        // Act
        GameFolderTree tree = held.ReadTree().Value;

        // Assert
        tree.IsOwnedByAdministrators.ShouldBeTrue();
    }

    [Fact]
    public void ReadTree_AFolderThePlayerOwns_IsNotOwnedByAdministrators()
    {
        // Arrange: the real owner read. An elevated run makes folders that Administrators own, so the owner is set.
        DirectoryInfo folder = new(GameFolder);
        DirectorySecurity security = folder.GetAccessControl(AccessControlSections.Owner);
        security.SetOwner(WindowsIdentity.GetCurrent().User!);
        folder.SetAccessControl(security);
        using IHeldGameFile held = _sut.Hold(GameFile).Value;

        // Act
        GameFolderTree tree = held.ReadTree().Value;

        // Assert
        tree.IsOwnedByAdministrators.ShouldBeFalse();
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
        GameFolderFacts facts = new(@"C:\Games\LOTRO\client_local_English.dat", @"C:\Windows", HasLauncher: true);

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

    private static IEnumerable<string> Upper(IEnumerable<string> paths) => paths.Select(path => path.ToUpperInvariant());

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
