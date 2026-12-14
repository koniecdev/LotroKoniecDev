using LotroKoniecDev.DesktopApp;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>Which starts the app refuses, because it needs no admin rights (owner decision of 2026-12-13 on #1707).</summary>
public sealed class AdminRightsCheckTests
{
    [Theory]
    [InlineData(ElevationType.Full, true)]
    [InlineData(ElevationType.Limited, false)]
    [InlineData(ElevationType.Default, false)]
    [InlineData(null, false)]
    public void MustRefuse_EachKindOfStart_RefusesOnlyTheOneWithANormalAlternative(object? elevationType, bool expected)
    {
        // Act: with UAC off every start is Default, so refusing it would lock the player out.
        bool mustRefuse = AdminRightsCheck.MustRefuse((ElevationType?)elevationType);

        // Assert
        mustRefuse.ShouldBe(expected);
    }

    [Fact]
    public void Read_ThisProcess_MatchesWhetherItRunsAsAdministrator()
    {
        // Act
        ElevationType? elevationType = AdminRightsCheck.Read();

        // Assert: Default fits both, because such an account has only one token.
        ElevationType split = Environment.IsPrivilegedProcess ? ElevationType.Full : ElevationType.Limited;
        new ElevationType?[] { split, ElevationType.Default }.ShouldContain(elevationType);
    }
}
