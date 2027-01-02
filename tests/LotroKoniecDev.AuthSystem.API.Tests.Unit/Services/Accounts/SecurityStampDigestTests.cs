using LotroKoniecDev.AuthSystem.API.Services.Accounts;
using Shouldly;

namespace LotroKoniecDev.AuthSystem.API.Tests.Unit.Services.Accounts;

public sealed class SecurityStampDigestTests
{
    /// <summary>
    /// A message can wait for days, so another version may read the digest than the one that wrote it. A
    /// changed format would drop every link that waits. The value is the SHA-256 test vector of "abc".
    /// </summary>
    [Fact]
    public void Of_KnownStamp_ReturnsItsSha256InBase64Url()
    {
        string digest = SecurityStampDigest.Of("abc");

        digest.ShouldBe("ungWv48Bz-pBQUDeXa4iI7ADYaOWF3qctBD_YfIAFa0");
    }

    [Fact]
    public void Of_StampsThatDifferOnlyInCase_ReturnsDifferentDigests()
    {
        string digest = SecurityStampDigest.Of("STAMP");

        digest.ShouldNotBe(SecurityStampDigest.Of("stamp"));
    }
}
