using System.Buffers.Binary;
using LotroKoniecDev.Application.Features.AppUpdating;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Tests.Shared;
using LotroKoniecDev.Tests.Unit.Shared;

namespace LotroKoniecDev.Tests.Unit.Tests.Features;

public sealed class ReleaseSignatureVerifierTests : IDisposable
{
    private const string ChecksumFile =
        "aa0c3c6a3b0e6f3e9c1d2b7a8e5f4c3b2a1908f7e6d5c4b3a29180f7e6d5c4b3  LotroPoPolsku-Setup-0.3.0.exe\n";

    private readonly ReleaseSignatureBuilder _signer = new();
    private readonly ReleaseSignatureBuilder _spareSigner = new();
    private readonly ReleaseSignatureBuilder _stranger = new();
    private readonly ReleaseSignatureVerifier _sut;

    public static TheoryData<string> ScalarEncodingsThatAreRefused => ["zero r", "zero s", "empty r", "too long r", "r only", "r, s and more"];

    [Fact]
    public void Verify_ASignatureByTheFirstTrustedKey_IsAccepted()
    {
        // Act
        Result result = _sut.Verify(ChecksumFile, _signer.Sign(ChecksumFile));

        // Assert
        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void Verify_ASignatureByTheSecondTrustedKey_IsAccepted()
    {
        // Act
        Result result = _sut.Verify(ChecksumFile, _spareSigner.Sign(ChecksumFile));

        // Assert
        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void Verify_ASignatureByAKeyTheAppDoesNotTrust_IsRefused()
    {
        // Act
        Result result = _sut.Verify(ChecksumFile, _stranger.Sign(ChecksumFile));

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.SignatureInvalidCode);
        result.Error.Message.ShouldContain("does not trust");
    }

    [Fact]
    public void Verify_AStrangersSignatureThatClaimsATrustedKey_IsRefused()
    {
        // Arrange
        string forged = _stranger.Sign(ChecksumFile, new SignatureParts { PublicKeyBlob = _signer.PublicKeyBlob });

        // Act
        Result result = _sut.Verify(ChecksumFile, forged);

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.SignatureInvalidCode);
        result.Error.Message.ShouldContain("does not match");
    }

    [Theory]
    [InlineData("bb0c3c6a3b0e6f3e9c1d2b7a8e5f4c3b2a1908f7e6d5c4b3a29180f7e6d5c4b3  LotroPoPolsku-Setup-0.3.0.exe\n")]
    [InlineData("aa0c3c6a3b0e6f3e9c1d2b7a8e5f4c3b2a1908f7e6d5c4b3a29180f7e6d5c4b3  LotroPoPolsku-Setup-0.9.0.exe\n")]
    [InlineData("aa0c3c6a3b0e6f3e9c1d2b7a8e5f4c3b2a1908f7e6d5c4b3a29180f7e6d5c4b3  LotroPoPolsku-Setup-0.3.0.exe")]
    [InlineData("aa0c3c6a3b0e6f3e9c1d2b7a8e5f4c3b2a1908f7e6d5c4b3a29180f7e6d5c4b3  LotroPoPolsku-Setup-0.3.0.exe\r\n")]
    [InlineData("")]
    public void Verify_AFileOtherThanTheSignedOne_IsRefused(string otherFile)
    {
        // Act
        Result result = _sut.Verify(otherFile, _signer.Sign(ChecksumFile));

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.SignatureInvalidCode);
        result.Error.Message.ShouldContain("does not match");
    }

    [Fact]
    public void Verify_ASignatureMadeWithoutATouch_IsRefused()
    {
        // Arrange: a correct signature over flags that say the key was not touched.
        string signature = _signer.Sign(ChecksumFile, new SignatureParts { Flags = 0x04 });

        // Act
        Result result = _sut.Verify(ChecksumFile, signature);

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.SignatureInvalidCode);
        result.Error.Message.ShouldContain("without a touch");
    }

    [Theory]
    [InlineData(0x01)]
    [InlineData(0x21)]
    public void Verify_ASignatureMadeWithoutThePin_IsRefused(byte flags)
    {
        // Arrange: a correct signature over flags that say no PIN was given.
        string signature = _signer.Sign(ChecksumFile, new SignatureParts { Flags = flags });

        // Act
        Result result = _sut.Verify(ChecksumFile, signature);

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.SignatureInvalidCode);
        result.Error.Message.ShouldContain("without the key's PIN");
    }

    [Fact]
    public void Verify_OtherFlagsBesideTouchAndPin_AreAccepted()
    {
        // Arrange: only the touch (0x01) and the PIN (0x04) count; a key may set other bits too.
        string signature = _signer.Sign(ChecksumFile, new SignatureParts { Flags = 0x25 });

        // Act
        Result result = _sut.Verify(ChecksumFile, signature);

        // Assert
        result.IsSuccess.ShouldBeTrue();
    }

    [Theory]
    [InlineData("file")]
    [InlineData("lotro-desktop-release-x")]
    [InlineData("")]
    public void Verify_ASignatureForAnotherNamespace_IsRefused(string signatureNamespace)
    {
        // Arrange
        string signature = _signer.Sign(ChecksumFile, new SignatureParts { Namespace = signatureNamespace });

        // Act
        Result result = _sut.Verify(ChecksumFile, signature);

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.SignatureInvalidCode);
        result.Error.Message.ShouldContain("namespace");
    }

    [Fact]
    public void Verify_ASignatureOverSha512_IsRefused()
    {
        // Arrange: ssh-keygen's default, which the signing script must override.
        string signature = _signer.Sign(ChecksumFile, new SignatureParts { HashAlgorithm = "sha512" });

        // Act
        Result result = _sut.Verify(ChecksumFile, signature);

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.SignatureInvalidCode);
        result.Error.Message.ShouldContain("not made over SHA-256");
    }

    [Fact]
    public void Verify_ASha256SignatureRelabelledSha512_IsRefused()
    {
        // Arrange: the signature is over SHA-256, only the envelope's hash name says otherwise.
        byte[] blob = _signer.SignatureBlob(ChecksumFile, new SignatureParts());
        int hashName = blob.AsSpan().IndexOf("sha256"u8);
        "sha512"u8.CopyTo(blob.AsSpan(hashName));

        // Act
        Result result = _sut.Verify(ChecksumFile, ReleaseSignatureBuilder.Armor(blob));

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.SignatureInvalidCode);
        result.Error.Message.ShouldContain("not made over SHA-256");
    }

    [Fact]
    public void Verify_ANonEmptyReservedField_IsRefused()
    {
        // Arrange: OpenSSH would ignore it; the app reads no byte it does not check.
        string signature = _signer.Sign(ChecksumFile, new SignatureParts { Reserved = [1] });

        // Act
        Result result = _sut.Verify(ChecksumFile, signature);

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.SignatureInvalidCode);
        result.Error.Message.ShouldContain("reserved");
    }

    [Theory]
    [InlineData("webauthn-sk-ecdsa-sha2-nistp256@openssh.com")]
    [InlineData("ecdsa-sha2-nistp256")]
    [InlineData("ssh-ed25519")]
    public void Verify_AnotherSignatureType_IsRefused(string signatureType)
    {
        // Arrange
        string signature = _signer.Sign(ChecksumFile, new SignatureParts { SignatureType = signatureType });

        // Act
        Result result = _sut.Verify(ChecksumFile, signature);

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.SignatureInvalidCode);
        result.Error.Message.ShouldContain("not a FIDO2");
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a signature")]
    [InlineData("-----BEGIN SSH SIGNATURE-----\n-----END SSH SIGNATURE-----\n")]
    [InlineData("-----BEGIN SSH SIGNATURE-----\nU1NIU0lH!!!\n-----END SSH SIGNATURE-----\n")]
    [InlineData("-----BEGIN SSH SIGNATURE-----\nU1NIU0lH\n")]
    [InlineData("-----BEGIN PGP SIGNATURE-----\nU1NIU0lH\n-----END PGP SIGNATURE-----\n")]
    [InlineData("-----BEGIN SSH SIGNATURE-----END SSH SIGNATURE-----")]
    public void Verify_AFileThatIsNotAnArmoredSignature_IsRefused(string signatureFile)
    {
        // Act
        Result result = _sut.Verify(ChecksumFile, signatureFile);

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.SignatureInvalidCode);
    }

    [Fact]
    public void Verify_AGoodBlobUnderAnotherBeginLine_IsRefused()
    {
        // Arrange: only the end line is right.
        string armored = _signer.Sign(ChecksumFile).Replace("BEGIN SSH SIGNATURE", "BEGIN PGP SIGNATURE", StringComparison.Ordinal);

        // Act
        Result result = _sut.Verify(ChecksumFile, armored);

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.SignatureInvalidCode);
        result.Error.Message.ShouldContain("not an armored SSH signature");
    }

    [Fact]
    public void Verify_AGoodBlobUnderAnotherEndLine_IsRefused()
    {
        // Arrange: only the begin line is right.
        string armored = _signer.Sign(ChecksumFile).Replace("END SSH SIGNATURE", "END PGP SIGNATURE", StringComparison.Ordinal);

        // Act
        Result result = _sut.Verify(ChecksumFile, armored);

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.SignatureInvalidCode);
        result.Error.Message.ShouldContain("not an armored SSH signature");
    }

    [Fact]
    public void Verify_TextBeforeTheArmor_IsRefused()
    {
        // Act
        Result result = _sut.Verify(ChecksumFile, "hello\n" + _signer.Sign(ChecksumFile));

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.SignatureInvalidCode);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(40)]
    public void Verify_ACutBlob_IsRefused(int bytesCut)
    {
        // Arrange
        byte[] blob = _signer.SignatureBlob(ChecksumFile, new SignatureParts());

        // Act
        Result result = _sut.Verify(ChecksumFile, ReleaseSignatureBuilder.Armor(blob[..^bytesCut]));

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.SignatureInvalidCode);
    }

    [Theory]
    [InlineData(0x80000000)]
    [InlineData(0xFFFFFFFF)]
    public void Verify_ALengthFieldOfTwoGibOrMore_IsRefused(uint length)
    {
        // Arrange: the length of the public key sits right after the magic and the version.
        byte[] blob = _signer.SignatureBlob(ChecksumFile, new SignatureParts());
        BinaryPrimitives.WriteUInt32BigEndian(blob.AsSpan(10), length);

        // Act
        Result result = _sut.Verify(ChecksumFile, ReleaseSignatureBuilder.Armor(blob));

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.SignatureInvalidCode);
        result.Error.Message.ShouldContain("not an SSHSIG");
    }

    [Fact]
    public void Verify_ABlobWithTrailingBytes_IsRefused()
    {
        // Arrange
        byte[] blob = _signer.SignatureBlob(ChecksumFile, new SignatureParts());

        // Act
        Result result = _sut.Verify(ChecksumFile, ReleaseSignatureBuilder.Armor([.. blob, 0]));

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.SignatureInvalidCode);
        result.Error.Message.ShouldContain("not an SSHSIG");
    }

    [Fact]
    public void Verify_AnotherMagic_IsRefused()
    {
        // Arrange: "SSHSIX" instead of "SSHSIG".
        byte[] blob = _signer.SignatureBlob(ChecksumFile, new SignatureParts());
        blob[5] = (byte)'X';

        // Act
        Result result = _sut.Verify(ChecksumFile, ReleaseSignatureBuilder.Armor(blob));

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.SignatureInvalidCode);
        result.Error.Message.ShouldContain("not an SSHSIG");
    }

    [Fact]
    public void Verify_BytesAfterTheCounterInsideTheSignature_AreRefused()
    {
        // Arrange
        string signature = _signer.Sign(ChecksumFile, new SignatureParts { SignatureTrailer = [0] });

        // Act
        Result result = _sut.Verify(ChecksumFile, signature);

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.SignatureInvalidCode);
        result.Error.Message.ShouldContain("not a FIDO2");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Verify_AnotherSignatureFormatVersion_IsRefused(byte version)
    {
        // Arrange: the version is the last byte of the uint32 right after the six magic bytes.
        byte[] blob = _signer.SignatureBlob(ChecksumFile, new SignatureParts());
        blob[9] = version;

        // Act
        Result result = _sut.Verify(ChecksumFile, ReleaseSignatureBuilder.Armor(blob));

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.SignatureInvalidCode);
        result.Error.Message.ShouldContain("not an SSHSIG");
    }

    [Fact]
    public void Verify_AnyLineWrapping_IsRead()
    {
        // Arrange: OpenSSH wraps at 70 characters, its protocol text says 76, Windows may add CR.
        byte[] blob = _signer.SignatureBlob(ChecksumFile, new SignatureParts());
        string base64 = Convert.ToBase64String(blob);
        string signature = $"-----BEGIN SSH SIGNATURE-----\r\n{base64[..76]}\r\n{base64[76..]}\r\n-----END SSH SIGNATURE-----";

        // Act
        Result result = _sut.Verify(ChecksumFile, signature);

        // Assert
        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void Verify_RAndSWithTheSignBytePrefix_AreAccepted()
    {
        // Arrange: about one signature in four has both values with the top bit set (33-byte mpints).
        string signature = SignUntil((r, s) => (r[0] & 0x80) != 0 && (s[0] & 0x80) != 0);

        // Act
        Result result = _sut.Verify(ChecksumFile, signature);

        // Assert
        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void Verify_AnRShorterThan32Bytes_IsAccepted()
    {
        // Arrange: about one signature in 256 has an r whose first byte is zero (a 31-byte mpint).
        string signature = SignUntil((r, _) => r[0] == 0 && (r[1] & 0x80) == 0);

        // Act
        Result result = _sut.Verify(ChecksumFile, signature);

        // Assert
        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void Verify_ANegativeMpint_IsRefused()
    {
        // Arrange: a value with the top bit set and no zero byte before it reads as negative.
        string signature = SignUntil(
            (r, _) => (r[0] & 0x80) != 0,
            (r, s) => [.. ReleaseSignatureBuilder.SshString(r), .. ReleaseSignatureBuilder.SshString(ReleaseSignatureBuilder.Mpint(s))]);

        // Act
        Result result = _sut.Verify(ChecksumFile, signature);

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.SignatureInvalidCode);
        result.Error.Message.ShouldContain("not a FIDO2");
    }

    [Theory]
    [MemberData(nameof(ScalarEncodingsThatAreRefused))]
    public void Verify_ABrokenScalarPart_IsRefused(string encoding)
    {
        // Arrange
        string signature = _signer.Sign(ChecksumFile, new SignatureParts
        {
            EncodeScalars = (r, s) => encoding switch
            {
                "zero r" => [.. ReleaseSignatureBuilder.SshString([0]), .. ReleaseSignatureBuilder.SshString(ReleaseSignatureBuilder.Mpint(s))],
                "zero s" => [.. ReleaseSignatureBuilder.SshString(ReleaseSignatureBuilder.Mpint(r)), .. ReleaseSignatureBuilder.SshString([0])],
                "empty r" => [.. ReleaseSignatureBuilder.SshString([]), .. ReleaseSignatureBuilder.SshString(ReleaseSignatureBuilder.Mpint(s))],
                "too long r" => [.. ReleaseSignatureBuilder.SshString([0, 1, .. new byte[32]]), .. ReleaseSignatureBuilder.SshString(ReleaseSignatureBuilder.Mpint(s))],
                "r only" => ReleaseSignatureBuilder.SshString(ReleaseSignatureBuilder.Mpint(r)),
                _ => [.. ReleaseSignatureBuilder.SshString(ReleaseSignatureBuilder.Mpint(r)), .. ReleaseSignatureBuilder.SshString(ReleaseSignatureBuilder.Mpint(s)), 0]
            }
        });

        // Act
        Result result = _sut.Verify(ChecksumFile, signature);

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.SignatureInvalidCode);
        result.Error.Message.ShouldContain("not a FIDO2");
    }

    [Theory]
    [MemberData(nameof(DesktopReleaseSignatureGoldenCases.BothKeys), MemberType = typeof(DesktopReleaseSignatureGoldenCases))]
    public void Verify_TheRealKeysSignatures_AreAcceptedByTheEmbeddedSigners(string signature)
    {
        // Act
        Result result = new ReleaseSignatureVerifier().Verify(DesktopReleaseSignatureGoldenCases.SignedChecksumFile, signature);

        // Assert
        result.IsSuccess.ShouldBeTrue();
    }

    [Theory]
    [MemberData(nameof(DesktopReleaseSignatureGoldenCases.BothKeys), MemberType = typeof(DesktopReleaseSignatureGoldenCases))]
    public void Verify_TheRealKeysSignaturesOverAnotherVersion_AreRefused(string signature)
    {
        // Arrange: the same file for 0.0.1, as a signed file brought back under a higher tag would read.
        string otherVersion = DesktopReleaseSignatureGoldenCases.SignedChecksumFile.Replace("0.0.0", "0.0.1", StringComparison.Ordinal);

        // Act
        Result result = new ReleaseSignatureVerifier().Verify(otherVersion, signature);

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.SignatureInvalidCode);
    }

    [Fact]
    public void Verify_TheRealMainKeysSignature_IsRefusedByAVerifierThatTrustsOtherKeys()
    {
        // Act
        Result result = _sut.Verify(
            DesktopReleaseSignatureGoldenCases.SignedChecksumFile, DesktopReleaseSignatureGoldenCases.MainKeySignature);

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.AppUpdate.SignatureInvalidCode);
        result.Error.Message.ShouldContain("does not trust");
    }

    [Theory]
    [InlineData("")]
    [InlineData("# only a comment\n")]
    [InlineData("ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOMqqnkVzrm0SdG6UOoqKLsabgH5C9okWi0dh2l9GKJl x")]
    [InlineData("sk-ecdsa-sha2-nistp256@openssh.com not-base64 x")]
    [InlineData("sk-ecdsa-sha2-nistp256@openssh.com")]
    public void Constructor_ASignersFileWithNoUsableKey_Throws(string signersFile)
    {
        Should.Throw<InvalidOperationException>(() => new ReleaseSignatureVerifier(signersFile));
    }

    public void Dispose()
    {
        _signer.Dispose();
        _spareSigner.Dispose();
        _stranger.Dispose();
    }

    public ReleaseSignatureVerifierTests()
    {
        _sut = new ReleaseSignatureVerifier($"# test keys\n{_signer.SignersLine}\n\n{_spareSigner.SignersLine}\n");
    }

    private string SignUntil(Func<byte[], byte[], bool> wanted, Func<byte[], byte[], byte[]>? encode = null)
    {
        for (int attempt = 0; attempt < 20_000; attempt++)
        {
            bool found = false;
            string signature = _signer.Sign(ChecksumFile, new SignatureParts
            {
                EncodeScalars = (r, s) =>
                {
                    found = wanted(r, s);
                    return encode is null
                        ? [.. ReleaseSignatureBuilder.SshString(ReleaseSignatureBuilder.Mpint(r)), .. ReleaseSignatureBuilder.SshString(ReleaseSignatureBuilder.Mpint(s))]
                        : encode(r, s);
                }
            });

            if (found)
            {
                return signature;
            }
        }

        throw new InvalidOperationException("No signature with the wanted values came up.");
    }
}
