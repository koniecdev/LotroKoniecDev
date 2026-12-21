using System.Text;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.DesktopApp;
using LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;
using LotroKoniecDev.Domain.Core.Monads;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>
/// Where the app keeps its own files (#1464): under the exe's folder, which the installer puts in the
/// player's own profile (#1707). Nothing goes anywhere else, so an uninstall and a bug report have one place
/// to look at.
/// </summary>
public sealed class DesktopAppDataFolderTests : IDisposable
{
    private static readonly string ExeFolder = AppContext.BaseDirectory;

    private readonly string _updatesFolder = Path.Combine(ExeFolder, "updates");
    private readonly bool _updatesFolderExisted;
    private string? _downloadFolder;

    public void Dispose()
    {
        if (!_updatesFolderExisted && Directory.Exists(_updatesFolder))
        {
            Directory.Delete(_updatesFolder, recursive: true);
        }
        else if (_downloadFolder is not null && Directory.Exists(_downloadFolder))
        {
            Directory.Delete(_downloadFolder, recursive: true);
        }
    }

    [Fact]
    public void SettingsFilePath_TheAppsSettings_SitInTheDataFolderNextToTheExe()
    {
        // Act
        string settingsFilePath = DesktopAppDependencyInjection.SettingsFilePath;

        // Assert
        settingsFilePath.ShouldBe(Path.Combine(ExeFolder, "data", "config.json"));
    }

    [Fact]
    public void ConsentFilePath_ThePlayersConsent_SitsInTheDataFolderNextToTheExe()
    {
        // Act
        string consentFilePath = DesktopAppDependencyInjection.ConsentFilePath;

        // Assert: the privacy policy names this file (spec 0021).
        consentFilePath.ShouldBe(Path.Combine(ExeFolder, "data", "consent.json"));
    }

    [Fact]
    public void LogFilePath_TheAppsLog_SitsInTheDataFolderNextToTheExe()
    {
        // Act
        string logFilePath = Program.LogFilePath;

        // Assert
        logFilePath.ShouldBe(Path.Combine(ExeFolder, "data", "LotroPoPolsku.log"));
    }

    [Fact]
    public async Task BuildServiceProvider_TheUpdateWorkspace_KeepsDownloadsAndTheInstallerLogInTheUpdatesFolderNextToTheExe()
    {
        // Arrange
        using ServiceProvider serviceProvider = DesktopAppDependencyInjection.BuildServiceProvider();
        IAppUpdateWorkspace sut = serviceProvider.GetRequiredService<IAppUpdateWorkspace>();

        // Act
        Result<string> downloadFolder = sut.CreateDownloadFolder();
        _downloadFolder = downloadFolder.IsSuccess ? downloadFolder.Value : null;
        Result<string> installerLog = await sut.PrepareInstallerLogPathAsync(CancellationToken.None);

        // Assert
        downloadFolder.IsSuccess.ShouldBeTrue();
        installerLog.IsSuccess.ShouldBeTrue();
        Path.GetDirectoryName(downloadFolder.Value).ShouldBe(_updatesFolder);
        installerLog.Value.ShouldBe(Path.Combine(_updatesFolder, "update-install.log"));
    }

    [Fact]
    public async Task BuildServiceProvider_TheInstallersLogInAReport_IsTheWholeFileTheUpdateHasTheInstallerWrite()
    {
        // Arrange: a report of a failed update reads the file Setup wrote, with its UTF-8 mark, and keeps every line,
        // because a failed restore writes a line per file per try (owner decision on #1723).
        using ServiceProvider serviceProvider = DesktopAppDependencyInjection.BuildServiceProvider();
        string installerLog = (await serviceProvider.GetRequiredService<IAppUpdateWorkspace>().PrepareInstallerLogPathAsync(CancellationToken.None)).Value;
        string log = string.Concat(Enumerable.Range(1, 300).Select(line => $"line {line} that Setup wrote\r\n"));
        File.WriteAllText(installerLog, log, new UTF8Encoding(true));

        // Act
        IDesktopLogReader sut = serviceProvider.GetRequiredService<ErrorReportLogSources>().Installer.Reader;

        // Assert
        sut.ReadTail(sut.ReadLength()).ShouldBe(log);
        sut.LogFolder.ShouldBe(_updatesFolder);
    }

    [Fact]
    public void BuildServiceProvider_ThePatchWorkspace_KeepsEveryTranslationCopyInTheDataFolderNextToTheExe()
    {
        // Arrange
        using ServiceProvider serviceProvider = DesktopAppDependencyInjection.BuildServiceProvider();

        // Act
        IDesktopPatchWorkspace sut = serviceProvider.GetRequiredService<IDesktopPatchWorkspace>();

        // Assert: the patcher writes small files next to these, so none may sit in a folder the player chose (#42).
        string dataFolder = Path.Combine(ExeFolder, "data");
        DesktopPatchFiles files = sut.FilesFor(Path.Combine(ExeFolder, "LOTRO", "client_local_English.dat"));
        sut.DownloadedTranslationFilePath.ShouldBe(Path.Combine(dataFolder, "download", "polish.txt"));
        Path.GetDirectoryName(Path.GetDirectoryName(files.WorkingTranslationFilePath)).ShouldBe(Path.Combine(dataFolder, "games"));
        Path.GetDirectoryName(files.GameVersionFilePath).ShouldBe(Path.GetDirectoryName(files.WorkingTranslationFilePath));
    }

    public DesktopAppDataFolderTests()
    {
        _updatesFolderExisted = Directory.Exists(_updatesFolder);
    }
}
