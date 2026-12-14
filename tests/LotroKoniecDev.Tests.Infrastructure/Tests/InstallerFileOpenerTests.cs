using System.ComponentModel;
using System.Diagnostics;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Infrastructure.Windows.AppUpdating;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>The held installer against the real filesystem (spec 0016). A start needs no admin rights (#1707).</summary>
public sealed class InstallerFileOpenerTests : IDisposable
{
    /// <summary>Independently computed (shell <c>printf 'installer bytes' | sha256sum</c>).</summary>
    private const string ContentHash = "e34210a6de4f653edf588301431c3d69a633638cbf587345cc50a7fed9f38f4c";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"lotro-installer-opener-tests-{Guid.NewGuid():N}");
    private readonly InstallerFileOpener _sut = new();

    private string InstallerPath => Path.Combine(_directory, "LotroPoPolsku-Setup-0.3.0.exe");

    /// <summary>
    /// A start test leaves a short-lived program running from this folder, and Windows refuses to
    /// delete a running exe, so the clean-up tries for a few seconds and then leaves the temp folder.
    /// </summary>
    public void Dispose()
    {
        for (int attempt = 0; attempt < 50 && Directory.Exists(_directory); attempt++)
        {
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(TimeSpan.FromMilliseconds(200));
            }
        }
    }

    [Fact]
    public void Open_AFile_ReturnsItsLowerCaseSha256()
    {
        // Arrange
        WriteInstaller();

        // Act
        Result<IOpenedInstaller> opened = _sut.Open(InstallerPath);

        // Assert
        using IOpenedInstaller installer = opened.Value;
        installer.Sha256Hex.ShouldBe(ContentHash);
    }

    [Fact]
    public void Open_WhileHeld_NoOtherProgramCanWriteDeleteOrRenameIt()
    {
        // Arrange
        WriteInstaller();
        using IOpenedInstaller installer = _sut.Open(InstallerPath).Value;

        // Act + Assert: until the installer has started, no other program can change what was hashed.
        Should.Throw<IOException>(() => File.WriteAllText(InstallerPath, "swapped"));
        Should.Throw<IOException>(() => File.Delete(InstallerPath));
        Should.Throw<IOException>(() => File.Move(InstallerPath, InstallerPath + ".old"));
    }

    [Fact]
    public void Open_WhileHeld_OtherReadersCanStillOpenIt()
    {
        // Arrange
        WriteInstaller();
        using IOpenedInstaller installer = _sut.Open(InstallerPath).Value;

        // Act: Windows opens the file for reading to start it, and Inno Setup reads it again the same way.
        string content = File.ReadAllText(InstallerPath);

        // Assert
        content.ShouldBe("installer bytes");
    }

    [Fact]
    public void Dispose_AHeldInstaller_ReleasesTheFile()
    {
        // Arrange
        WriteInstaller();
        IOpenedInstaller installer = _sut.Open(InstallerPath).Value;

        // Act
        installer.Dispose();

        // Assert
        File.Delete(InstallerPath);
        File.Exists(InstallerPath).ShouldBeFalse();
    }

    [Fact]
    public void CreateStartInfo_AnInstaller_StartsItWithThePlayersOwnRights()
    {
        // Arrange
        const string arguments = "/SILENT \"/LOG=C:\\x y\\update-install.log\"";

        // Act
        ProcessStartInfo startInfo = InstallerFileOpener.CreateStartInfo(InstallerPath, arguments);

        // Assert
        startInfo.Verb.ShouldBeEmpty();
        startInfo.UseShellExecute.ShouldBeFalse();
        startInfo.FileName.ShouldBe(InstallerPath);
        startInfo.Arguments.ShouldBe(arguments);
        startInfo.WorkingDirectory.ShouldBe(_directory);
    }

    [Fact]
    public void Start_AHeldInstaller_StartsTheHeldFileWithTheArguments()
    {
        // Arrange
        WriteInstaller();
        ProcessStartInfo? started = null;
        InstallerFileOpener sut = new(startInfo =>
        {
            started = startInfo;
            return Process.GetCurrentProcess();
        });
        using IOpenedInstaller installer = sut.Open(InstallerPath).Value;

        // Act
        Result start = installer.Start("/SILENT");

        // Assert
        start.IsSuccess.ShouldBeTrue();
        started.ShouldNotBeNull().FileName.ShouldBe(Path.GetFullPath(InstallerPath));
        started.Arguments.ShouldBe("/SILENT");
    }

    [Theory]
    [InlineData(2)]
    [InlineData(193)]
    [InlineData(740)]
    public void Start_WindowsRefusesTheStart_IsAnInstallerStartFailure(int win32Error)
    {
        // Arrange: 740 is an installer that asks for admin rights, which ours never does.
        WriteInstaller();
        InstallerFileOpener sut = new(_ => throw new Win32Exception(win32Error));
        using IOpenedInstaller installer = sut.Open(InstallerPath).Value;

        // Act
        Result start = installer.Start("/SILENT");

        // Assert
        start.Error.Code.ShouldBe(DomainErrors.AppUpdate.InstallerStartFailedCode);
    }

    [Fact]
    public void Start_WindowsStartsNoProcess_IsAnInstallerStartFailure()
    {
        // Arrange
        WriteInstaller();
        InstallerFileOpener sut = new(_ => null);
        using IOpenedInstaller installer = sut.Open(InstallerPath).Value;

        // Act
        Result start = installer.Start("/SILENT");

        // Assert
        start.Error.Code.ShouldBe(DomainErrors.AppUpdate.InstallerStartFailedCode);
    }

    [Fact]
    public void Start_WhileTheFileIsHeld_StartsIt()
    {
        // Arrange: a small real program in place of the installer. The design rests on Windows starting
        // a file the app still holds with read sharing only.
        Directory.CreateDirectory(_directory);
        File.Copy(Path.Combine(Environment.SystemDirectory, "whoami.exe"), InstallerPath);
        using IOpenedInstaller installer = _sut.Open(InstallerPath).Value;

        // Act
        Result start = installer.Start(string.Empty);

        // Assert
        start.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void Start_AFileWindowsCannotRun_IsAnInstallerStartFailure()
    {
        // Arrange
        WriteInstaller();
        using IOpenedInstaller installer = _sut.Open(InstallerPath).Value;

        // Act
        Result start = installer.Start(string.Empty);

        // Assert
        start.Error.Code.ShouldBe(DomainErrors.AppUpdate.InstallerStartFailedCode);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("/no-such-switch", false)]
    public async Task Start_AProgramThatEnds_HandsBackItsExitCode(string arguments, bool endsWithZero)
    {
        // Arrange
        Directory.CreateDirectory(_directory);
        File.Copy(Path.Combine(Environment.SystemDirectory, "whoami.exe"), InstallerPath);
        IStartedInstaller started;
        using (IOpenedInstaller installer = _sut.Open(InstallerPath).Value)
        {
            started = installer.Start(arguments).Value;
        }

        // Act
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        int exitCode;
        using (started)
        {
            exitCode = await started.WaitForExitAsync(timeout.Token);
        }

        // Assert
        (exitCode == 0).ShouldBe(endsWithZero);
    }

    [Fact]
    public void Open_AMissingFile_IsAFileSystemError()
    {
        // Act
        Result<IOpenedInstaller> opened = _sut.Open(InstallerPath);

        // Assert
        opened.Error.Code.ShouldBe(DomainErrors.AppUpdate.FileSystemErrorCode);
    }

    private void WriteInstaller()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(InstallerPath, "installer bytes");
    }
}
