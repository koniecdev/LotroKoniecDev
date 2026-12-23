using System.Diagnostics;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Infrastructure.Diagnostics;
using LotroKoniecDev.Primitives.Enums;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>
/// The refusals of the file check (#1248) that need Windows file semantics: an ACL set with
/// <c>icacls</c>, and the sharing violation of a file another handle holds. The other cases run on
/// any OS in <c>Infrastructure.Tests.Integration</c> (ADR-0033, 2026-11-18 amendment).
/// </summary>
public sealed class WriteAccessCheckerTests : IDisposable
{
    private static readonly byte[] FileContent = [0x4C, 0x4F, 0x54, 0x52, 0x4F];

    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), $"lotro-write-access-tests-{Guid.NewGuid():N}");

    private readonly WriteAccessChecker _sut = new();

    private string DatFilePath => Path.Combine(_directory, "client_local_English.dat");

    public void Dispose()
    {
        if (!Directory.Exists(_directory))
        {
            return;
        }

        // Best effort: when the ACL test could not restore its file, a throw here would hide the
        // test's own result.
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
        }
    }

    /// <summary>
    /// The game folder's own ACL gives Users read and execute rights only. That refusal is not the
    /// Read-only flag, so it needs its own advice.
    /// </summary>
    [Fact]
    public async Task CheckFile_FileWhoseAclGrantsReadButNotWrite_ShouldReportAccessDenied()
    {
        // Arrange
        CreateDatFile();
        string account = $"{Environment.UserDomainName}\\{Environment.UserName}";

        // A new temp file on the hosted runner has an explicit Administrators grant, which
        // /inheritance:r keeps and an elevated process writes through (#1450). /reset makes every
        // entry inherited first, so the ACL below ends as this account's read and execute only.
        int resetExitCode = await RunIcaclsAsync($"\"{DatFilePath}\" /reset");
        resetExitCode.ShouldBe(0, "the test could not reset its own ACL");

        try
        {
            // Never write this as /deny "(W)": FILE_GENERIC_WRITE includes SYNCHRONIZE, so denying it
            // blocks reads too (#629). The precondition checks below catch that trap.
            int aclExitCode = await RunIcaclsAsync($"\"{DatFilePath}\" /inheritance:r /grant:r \"{account}:(RX)\"");
            aclExitCode.ShouldBe(0, "the test could not set up its own ACL");

            CanOpen(DatFilePath, FileAccess.Read).ShouldBeTrue(
                "precondition: the ACL must still allow reads, or this proves nothing");
            CanOpen(DatFilePath, FileAccess.Write).ShouldBeFalse(
                "precondition: the ACL must deny writes, or this proves nothing");

            // Act
            DatFileWriteCheck check = _sut.CheckFile(DatFilePath);

            // Assert
            check.Refusal.ShouldBe(DatFileWriteRefusal.AccessDenied);
        }
        finally
        {
            // Best effort, so Dispose can delete the file. Never assert here: a failure would hide
            // what the test was reporting.
            _ = await RunIcaclsAsync($"\"{DatFilePath}\" /inheritance:e /grant \"{account}:(F)\"");
        }
    }

    [Fact]
    public void CheckFile_FileAnotherHandleHoldsWithoutSharing_ShouldReportInUse()
    {
        // Arrange
        CreateDatFile();
        using FileStream holder = File.Open(DatFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        // Act
        DatFileWriteCheck check = _sut.CheckFile(DatFilePath);

        // Assert
        check.Refusal.ShouldBe(DatFileWriteRefusal.InUse);
        check.OsReason.ShouldNotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData("(RX)", true)]
    [InlineData("(RX,WD)", false)]
    public async Task RefusesNewFiles_AFolderWhoseAclGivesTheseRights_SaysWhetherRightsAreMissing(string rights, bool expected)
    {
        // Arrange: as in the file test above, /reset first, so only this account's entry stays.
        Directory.CreateDirectory(_directory);
        string account = $"{Environment.UserDomainName}\\{Environment.UserName}";
        (await RunIcaclsAsync($"\"{_directory}\" /reset")).ShouldBe(0, "the test could not reset its own ACL");
        (await RunIcaclsAsync($"\"{_directory}\" /inheritance:r /grant:r \"{account}:{rights}\"")).ShouldBe(0, "the test could not set the ACL");

        try
        {
            // Act
            bool refuses = _sut.RefusesNewFiles(_directory);

            // Assert
            refuses.ShouldBe(expected);
        }
        finally
        {
            await RunIcaclsAsync($"\"{_directory}\" /reset /T");
        }
    }

    /// <summary>
    /// The right to make a folder without the right to make a file still lets a program fill the new folder,
    /// which it owns, later (#1707). (AD) is that right, without (WD).
    /// </summary>
    [Theory]
    [InlineData("(RX)", false)]
    [InlineData("(RX,AD)", true)]
    [InlineData("(RX,WD)", true)]
    public async Task CanAddTo_AFolderWhoseAclGivesTheseRights_SaysWhetherAnythingCanBeAdded(string rights, bool expected)
    {
        // Arrange: as in the file test above, /reset first, so only this account's entry stays.
        Directory.CreateDirectory(_directory);
        string account = $"{Environment.UserDomainName}\\{Environment.UserName}";
        (await RunIcaclsAsync($"\"{_directory}\" /reset")).ShouldBe(0, "the test could not reset its own ACL");
        (await RunIcaclsAsync($"\"{_directory}\" /inheritance:r /grant:r \"{account}:{rights}\"")).ShouldBe(0, "the test could not set the ACL");

        try
        {
            // Act
            bool canAdd = _sut.CanAddTo(_directory);

            // Assert
            canAdd.ShouldBe(expected);
        }
        finally
        {
            await RunIcaclsAsync($"\"{_directory}\" /reset /T");
        }
    }

    [Fact]
    public async Task CanAddTo_AFolderWhereANewFolderCannotBeDeleted_SaysYesAndLeavesThatFolder()
    {
        // Arrange: folders may be made, and the maker gets no right to delete one.
        Directory.CreateDirectory(_directory);
        string account = $"{Environment.UserDomainName}\\{Environment.UserName}";
        (await RunIcaclsAsync($"\"{_directory}\" /reset")).ShouldBe(0, "the test could not reset its own ACL");
        (await RunIcaclsAsync($"\"{_directory}\" /inheritance:r /grant:r \"{account}:(RX,AD)\"")).ShouldBe(0, "the test could not set the ACL");
        (await RunIcaclsAsync($"\"{_directory}\" /grant \"{account}:(CI)(IO)(RX)\"")).ShouldBe(0, "the test could not set the ACL");

        try
        {
            // Act
            bool canAdd = _sut.CanAddTo(_directory);

            // Assert: the answer stands although the folder it made stays.
            canAdd.ShouldBeTrue();
            Directory.GetDirectories(_directory).ShouldHaveSingleItem().ShouldContain(".lotrokoniec_foldertest_");
        }
        finally
        {
            await RunIcaclsAsync($"\"{_directory}\" /reset /T");
        }
    }

    private static bool CanOpen(string path, FileAccess access)
    {
        try
        {
            using FileStream stream = File.Open(path, FileMode.Open, access, FileShare.ReadWrite);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static async Task<int> RunIcaclsAsync(string arguments)
    {
        using Process process = new();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = "icacls",
            Arguments = arguments,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        process.Start();

        // Read both pipes at once: reading one to its end first can block when the other fills up.
        await Task.WhenAll(process.StandardError.ReadToEndAsync(), process.StandardOutput.ReadToEndAsync());
        await process.WaitForExitAsync();

        return process.ExitCode;
    }

    private void CreateDatFile()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllBytes(DatFilePath, FileContent);
    }
}
