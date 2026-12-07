using LotroKoniecDev.Application.Features.AppUpdating;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Tests.Shared;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>
/// The real keys' signatures through the embedded signers in a 32-bit Windows process, as the desktop
/// app runs them: there .NET checks ECDSA with Windows' own crypto, while the unit suite runs on
/// Linux (ADR-0080).
/// </summary>
public sealed class ReleaseSignatureVerifierTests
{
    [Theory]
    [MemberData(nameof(DesktopReleaseSignatureGoldenCases.BothKeys), MemberType = typeof(DesktopReleaseSignatureGoldenCases))]
    public void Verify_TheRealKeysSignatures_AreAccepted(string signature)
    {
        // Act
        Result result = new ReleaseSignatureVerifier().Verify(DesktopReleaseSignatureGoldenCases.SignedChecksumFile, signature);

        // Assert
        result.IsSuccess.ShouldBeTrue();
    }

    [Theory]
    [MemberData(nameof(DesktopReleaseSignatureGoldenCases.BothKeys), MemberType = typeof(DesktopReleaseSignatureGoldenCases))]
    public void Verify_TheRealKeysSignaturesOverAnotherFile_AreRefused(string signature)
    {
        // Arrange
        string otherVersion = DesktopReleaseSignatureGoldenCases.SignedChecksumFile.Replace("0.0.0", "0.0.1", StringComparison.Ordinal);

        // Act
        Result result = new ReleaseSignatureVerifier().Verify(otherVersion, signature);

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.SignatureInvalidCode);
    }
}
