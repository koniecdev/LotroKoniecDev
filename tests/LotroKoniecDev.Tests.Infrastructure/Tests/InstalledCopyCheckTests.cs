using System.Diagnostics;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.RegularExpressions;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Infrastructure.Windows.AppUpdating;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>
/// The real paths of real files, links included, with the registry value and the process path as stand-ins, so no
/// test reads the real registry or depends on where the test runner sits (#1712).
/// </summary>
public sealed partial class InstalledCopyCheckTests : IDisposable
{
    private static readonly FileSystemAccessRule NobodyReads = new(
        WindowsIdentity.GetCurrent().User!, FileSystemRights.ReadData, AccessControlType.Deny);

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"lotro-copy-check-tests-{Guid.NewGuid():N}");
    private readonly string _relativeRoot = $"lotro-copy-check-relative-{Guid.NewGuid():N}";

    private string InstallFolder => Path.Combine(_root, "Programs", "LotroPoPolsku");

    private string InstalledExe => Path.Combine(InstallFolder, InstalledCopyCheck.AppExeName);

    private string CopyFolder => Path.Combine(_root, "Copy");

    private string CopiedExe => Path.Combine(CopyFolder, InstalledCopyCheck.AppExeName);

    private string Junction => Path.Combine(_root, "link");

    public void Dispose()
    {
        if (Directory.Exists(Junction))
        {
            Directory.Delete(Junction);
        }

        if (Directory.Exists(_relativeRoot))
        {
            Directory.Delete(_relativeRoot, recursive: true);
        }

        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Check_TheInstalledProgram_IsThisCopy()
    {
        // Act
        RunningCopy answer = Check(InstallFolder, InstalledExe);

        // Assert
        answer.ShouldBe(RunningCopy.ThisCopy);
    }

    [Fact]
    public void Check_ThePathInOtherLetterCase_IsThisCopy()
    {
        // Act
        RunningCopy answer = Check(InstallFolder.ToLowerInvariant(), InstalledExe.ToUpperInvariant());

        // Assert
        answer.ShouldBe(RunningCopy.ThisCopy);
    }

    [Fact]
    public void Check_ARecordedFolderThatEndsWithABackslash_IsThisCopy()
    {
        // Act
        RunningCopy answer = Check(InstallFolder + Path.DirectorySeparatorChar, InstalledExe);

        // Assert
        answer.ShouldBe(RunningCopy.ThisCopy);
    }

    [Fact]
    public void Check_AStartThroughAJunctionToTheInstallFolder_IsThisCopy()
    {
        // Arrange: a player's own link to the install must not stop its updates.
        MakeJunction(Junction, InstallFolder);

        // Act
        RunningCopy answer = Check(InstallFolder, Path.Combine(Junction, InstalledCopyCheck.AppExeName));

        // Assert
        answer.ShouldBe(RunningCopy.ThisCopy);
    }

    [Fact]
    public void Check_ARecordedFolderThatRunsThroughAJunction_IsThisCopy()
    {
        // Arrange: for example a profile folder moved to another drive behind a link.
        MakeJunction(Junction, InstallFolder);

        // Act
        RunningCopy answer = Check(Junction, InstalledExe);

        // Assert
        answer.ShouldBe(RunningCopy.ThisCopy);
    }

    [Fact]
    public void Check_ACopyInAnotherFolder_IsAnotherCopy()
    {
        // Act
        RunningCopy answer = Check(InstallFolder, CopiedExe);

        // Assert
        answer.ShouldBe(RunningCopy.AnotherCopy);
    }

    [Fact]
    public void Check_AHardLinkToTheInstalledProgramInAnotherFolder_IsAnotherCopy()
    {
        // Arrange: the same file, but its updates folder would sit next to the link.
        File.Delete(CopiedExe);
        RunTool("cmd.exe", $"/c mklink /H \"{CopiedExe}\" \"{InstalledExe}\"");

        // Act
        RunningCopy answer = Check(InstallFolder, CopiedExe);

        // Assert
        answer.ShouldBe(RunningCopy.AnotherCopy);
    }

    [Fact]
    public void Check_ARenamedProgramInTheInstallFolder_IsAnotherCopy()
    {
        // Arrange: Setup starts only the program by its own name.
        string renamed = Path.Combine(InstallFolder, "LotroPoPolsku - kopia.exe");
        File.Copy(InstalledExe, renamed);

        // Act
        RunningCopy answer = Check(InstallFolder, renamed);

        // Assert
        answer.ShouldBe(RunningCopy.AnotherCopy);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"Programs\LotroPoPolsku")]
    [InlineData(@"\Programs\LotroPoPolsku")]
    [InlineData(@"C:Programs\LotroPoPolsku")]
    [InlineData("garbage\u0001value")]
    public void Check_NoUsableFolderOnRecord_IsNoInstalledApp(string? recorded)
    {
        // Act
        RunningCopy answer = Check(recorded, CopiedExe);

        // Assert: with nothing on record, Setup makes a new install (owner decision of 2026-12-21 on #1712).
        answer.ShouldBe(RunningCopy.NoInstalledApp);
    }

    [Fact]
    public void Check_ARecordedFolderWithALineBreak_IsNoInstalledApp()
    {
        // Act
        RunningCopy answer = Check(InstallFolder + "\r\nC:\\Other", CopiedExe);

        // Assert
        answer.ShouldBe(RunningCopy.NoInstalledApp);
    }

    [Fact]
    public void Check_ARelativeFolderThatNamesAProgramFromTheCurrentFolder_IsNoInstalledApp()
    {
        // Arrange: Setup never reads its folder against the current folder, so a program found that way is no install.
        string relativeFolder = Path.Combine(_relativeRoot, "LotroPoPolsku");
        string programFromCurrentFolder = Path.GetFullPath(Path.Combine(relativeFolder, InstalledCopyCheck.AppExeName));
        Directory.CreateDirectory(Path.GetDirectoryName(programFromCurrentFolder)!);
        File.WriteAllText(programFromCurrentFolder, "a program in the current folder");

        // Act
        RunningCopy answer = Check(relativeFolder, programFromCurrentFolder);

        // Assert
        answer.ShouldBe(RunningCopy.NoInstalledApp);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Check_ARootedFolderThatIsNotAFullPathAndNamesAProgram_IsNoInstalledApp(bool startsAtTheDriveRoot)
    {
        // Arrange: Windows reads "C:folder" against the current folder of drive C, and "\folder" against the current
        // drive. Setup reads neither that way, so a program found like this is no install.
        string folder = Path.GetFullPath(Path.Combine(_relativeRoot, "LotroPoPolsku"));
        string program = Path.Combine(folder, InstalledCopyCheck.AppExeName);
        Directory.CreateDirectory(folder);
        File.WriteAllText(program, "a program on the current drive");
        string driveRoot = Path.GetPathRoot(folder)!;
        string recorded = startsAtTheDriveRoot
            ? @"\" + folder[driveRoot.Length..]
            : driveRoot[..2] + Path.Combine(_relativeRoot, "LotroPoPolsku");
        // Without a real program behind the recorded folder the answer would be the same, and the test would prove nothing.
        File.Exists(Path.Combine(recorded, InstalledCopyCheck.AppExeName)).ShouldBeTrue();

        // Act
        RunningCopy answer = Check(recorded, program);

        // Assert
        answer.ShouldBe(RunningCopy.NoInstalledApp);
    }

    [Fact]
    public void Check_NoProgramInTheRecordedFolder_IsNoInstalledApp()
    {
        // Arrange
        File.Delete(InstalledExe);

        // Act
        RunningCopy answer = Check(InstallFolder, CopiedExe);

        // Assert
        answer.ShouldBe(RunningCopy.NoInstalledApp);
    }

    [Theory]
    [InlineData(typeof(SecurityException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    [InlineData(typeof(IOException))]
    public void Check_ARegistryReadThatFails_IsUnknown(Type exceptionType)
    {
        // Arrange
        InstalledCopyCheck sut = new(() => throw (Exception)Activator.CreateInstance(exceptionType)!, () => CopiedExe);

        // Act
        RunningCopy answer = sut.Check();

        // Assert
        answer.ShouldBe(RunningCopy.Unknown);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Check_NoProcessPath_IsUnknown(string? processPath)
    {
        // Act
        RunningCopy answer = Check(InstallFolder, processPath);

        // Assert
        answer.ShouldBe(RunningCopy.Unknown);
    }

    [Fact]
    public void Check_AnInstalledProgramAnotherProgramHoldsWithNoSharing_IsUnknown()
    {
        // Arrange
        using FileStream held = new(InstalledExe, FileMode.Open, FileAccess.Read, FileShare.None);

        // Act
        RunningCopy answer = Check(InstallFolder, CopiedExe);

        // Assert
        answer.ShouldBe(RunningCopy.Unknown);
    }

    [Fact]
    public void Check_ARunningProgramThatIsGone_IsUnknown()
    {
        // Act
        RunningCopy answer = Check(InstallFolder, Path.Combine(CopyFolder, "gone.exe"));

        // Assert
        answer.ShouldBe(RunningCopy.Unknown);
    }

    [Fact]
    public void Check_ARunningProgramWithNoPathOnADrive_IsUnknown()
    {
        // Act: the null device opens like a file, but Windows has no drive path for it.
        RunningCopy answer = Check(InstallFolder, "NUL");

        // Assert
        answer.ShouldBe(RunningCopy.Unknown);
    }

    [Fact]
    public void Check_AnInstalledProgramItsRightsDoNotLetTheCheckRead_IsUnknown()
    {
        // Arrange
        FileInfo installed = new(InstalledExe);
        FileSecurity security = installed.GetAccessControl();
        security.AddAccessRule(NobodyReads);
        installed.SetAccessControl(security);

        try
        {
            // Act
            RunningCopy answer = Check(InstallFolder, CopiedExe);

            // Assert
            answer.ShouldBe(RunningCopy.Unknown);
        }
        finally
        {
            security.RemoveAccessRule(NobodyReads);
            installed.SetAccessControl(security);
        }
    }

    [Fact]
    public void Check_WhileAnotherProgramHasTheInstalledProgramOpenToWriteAndDelete_StillAnswers()
    {
        // Arrange: Setup may be replacing the installed program; the check must neither block it nor fail. Delete on
        // close asks for the right to delete, which only an open that shares delete lets through.
        using FileStream held = new(
            InstalledExe, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.DeleteOnClose);

        // Act
        RunningCopy answer = Check(InstallFolder, InstalledExe);

        // Assert
        answer.ShouldBe(RunningCopy.ThisCopy);
    }

    [Fact]
    public void UninstallKeyAndProgramName_InTheInstallerScript_AreTheOnesTheCheckReads()
    {
        // Arrange
        string script = File.ReadAllText(Path.Combine(RepositoryRoot(), "installer", "LotroPoPolsku.iss"));

        // Act
        Match appId = AppIdLine().Match(script);
        Match appExeName = AppExeNameLine().Match(script);

        // Assert: Inno Setup names the key after the AppId, with "_is1" added.
        appId.Success.ShouldBeTrue();
        InstalledCopyCheck.UninstallKeyPath.ShouldBe(
            $@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{{{appId.Groups["guid"].Value}}}_is1");
        appExeName.Success.ShouldBeTrue();
        appExeName.Groups["value"].Value.ShouldBe(InstalledCopyCheck.AppExeName);
    }

    public InstalledCopyCheckTests()
    {
        Directory.CreateDirectory(InstallFolder);
        Directory.CreateDirectory(CopyFolder);
        File.WriteAllText(InstalledExe, "the installed program");
        File.WriteAllText(CopiedExe, "a copy of the installed program");
    }

    private static RunningCopy Check(string? recordedFolder, string? processPath) =>
        new InstalledCopyCheck(() => recordedFolder, () => processPath).Check();

    private static void MakeJunction(string junction, string target) =>
        RunTool("cmd.exe", $"/c mklink /J \"{junction}\" \"{target}\"");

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

    private static string RepositoryRoot()
    {
        DirectoryInfo? folder = new(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "LotroKoniecDev.slnx")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new DirectoryNotFoundException("No folder above the tests holds LotroKoniecDev.slnx.");
    }

    [GeneratedRegex(@"^AppId=\{\{(?<guid>[0-9A-F-]+)\}\s*$", RegexOptions.Multiline)]
    private static partial Regex AppIdLine();

    [GeneratedRegex(@"^\s*AppExeName\s*=\s*'(?<value>[^']*)';", RegexOptions.Multiline)]
    private static partial Regex AppExeNameLine();
}
