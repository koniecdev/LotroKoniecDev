using System.Security.AccessControl;
using System.Security.Principal;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Infrastructure.Storage;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>The one case of the old install's copy that needs a Windows access list (#1707).</summary>
public sealed class OldInstallDataCopierTests : IDisposable
{
    private static readonly FileSystemAccessRule NobodyLists = new(
        WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"lotro-old-install-tests-{Guid.NewGuid():N}");

    private string OldData => Path.Combine(_root, "old");

    private string NewData => Path.Combine(_root, "new");

    private DirectoryInfo OldGames => new(Path.Combine(OldData, "games"));

    public void Dispose()
    {
        DirectorySecurity security = OldGames.GetAccessControl();
        security.RemoveAccessRule(NobodyLists);
        OldGames.SetAccessControl(security);
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void CopyMissing_TheOldGamesFolderCannotBeListed_FailsButStillBringsTheSettings()
    {
        // Arrange
        DirectorySecurity security = OldGames.GetAccessControl();
        security.AddAccessRule(NobodyLists);
        OldGames.SetAccessControl(security);
        OldInstallDataCopier sut = new(OldData, NewData);

        // Act
        Result<int> copied = sut.CopyMissing();

        // Assert
        copied.Error.Code.ShouldBe(DomainErrors.OldInstallData.NotCopiedCode);
        File.ReadAllText(Path.Combine(NewData, "config.json")).ShouldBe("the settings");
    }

    public OldInstallDataCopierTests()
    {
        OldGames.Create();
        File.WriteAllText(Path.Combine(OldData, "config.json"), "the settings");
    }
}
