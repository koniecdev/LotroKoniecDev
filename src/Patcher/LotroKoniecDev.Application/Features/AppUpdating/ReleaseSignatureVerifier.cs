using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using LotroKoniecDev.Domain.Core.Errors;

namespace LotroKoniecDev.Application.Features.AppUpdating;

/// <summary>
/// Checks the maintainer's hardware-key signature over a release's SHA-256 file (ADR-0080). It reads
/// what <c>ssh-keygen -Y sign</c> writes for a FIDO2 <c>sk-ecdsa-sha2-nistp256@openssh.com</c> key
/// (OpenSSH PROTOCOL.sshsig and PROTOCOL.u2f) and accepts it only from a pinned key, in the release
/// namespace, over SHA-256, made with a touch and the PIN. Anything else is refused.
/// </summary>
internal sealed class ReleaseSignatureVerifier
{
    private const string SignersResourceName = "LotroKoniecDev.Application.DesktopReleaseSigners";

    private const string ArmorBegin = "-----BEGIN SSH SIGNATURE-----";

    private const string ArmorEnd = "-----END SSH SIGNATURE-----";

    private const string KeyType = "sk-ecdsa-sha2-nistp256@openssh.com";

    private const string CurveName = "nistp256";

    private const string MessageHashAlgorithm = "sha256";

    private const uint SignatureFormatVersion = 1;

    private const byte UserPresentFlag = 0x01;

    private const byte UserVerifiedFlag = 0x04;

    private const int CoordinateBytes = 32;

    private const byte UncompressedPointPrefix = 0x04;

    private readonly IReadOnlyList<TrustedKey> _trustedKeys;

    private static ReadOnlySpan<byte> Magic => "SSHSIG"u8;

    /// <summary>
    /// Checks <paramref name="armoredSignature"/> against the UTF-8 bytes of
    /// <paramref name="signedText"/>, the same text the caller parses next.
    /// </summary>
    public Result Verify(string signedText, string armoredSignature)
    {
        ArgumentNullException.ThrowIfNull(signedText);
        ArgumentNullException.ThrowIfNull(armoredSignature);

        if (!TryDearmor(armoredSignature, out byte[]? blob))
        {
            return Refused("the file is not an armored SSH signature");
        }

        SshWireReader reader = new(blob);
        if (!reader.TryReadBytes(Magic.Length, out ReadOnlySpan<byte> magic)
            || !magic.SequenceEqual(Magic)
            || !reader.TryReadUInt32(out uint version)
            || version != SignatureFormatVersion
            || !reader.TryReadString(out ReadOnlySpan<byte> publicKey)
            || !reader.TryReadString(out ReadOnlySpan<byte> signatureNamespace)
            || !reader.TryReadString(out ReadOnlySpan<byte> reserved)
            || !reader.TryReadString(out ReadOnlySpan<byte> hashAlgorithm)
            || !reader.TryReadString(out ReadOnlySpan<byte> signature)
            || !reader.IsAtEnd)
        {
            return Refused("the signature is not an SSHSIG version 1 blob");
        }

        TrustedKey? key = FindTrustedKey(publicKey);
        if (key is null)
        {
            return Refused("the signature was made by a key the app does not trust");
        }

        if (!signatureNamespace.SequenceEqual(Encoding.ASCII.GetBytes(DesktopReleasePolicy.SignatureNamespace)))
        {
            return Refused("the signature was made for another purpose (namespace)");
        }

        // OpenSSH always signs an empty reserved field and ignores the one in the blob; we refuse a
        // non-empty one, so no byte of the blob goes unchecked.
        if (!reserved.IsEmpty)
        {
            return Refused("the signature's reserved field is not empty");
        }

        if (!hashAlgorithm.SequenceEqual(Encoding.ASCII.GetBytes(MessageHashAlgorithm)))
        {
            return Refused("the signature is not made over SHA-256");
        }

        if (!TryReadSkSignature(signature, out byte[]? ecdsaSignature, out byte flags, out uint counter))
        {
            return Refused("the signature is not a FIDO2 ECDSA P-256 signature");
        }

        if ((flags & UserPresentFlag) == 0)
        {
            return Refused("the signature was made without a touch on the key");
        }

        if ((flags & UserVerifiedFlag) == 0)
        {
            return Refused("the signature was made without the key's PIN");
        }

        byte[] signedData = AuthenticatorData(key, flags, counter, Encoding.UTF8.GetBytes(signedText));
        using ECDsa ecdsa = key.CreatePublicKey();
        return ecdsa.VerifyData(signedData, ecdsaSignature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)
            ? Result.Success()
            : Refused("the signature does not match the SHA-256 file");
    }

    public ReleaseSignatureVerifier()
        : this(ReadEmbeddedSigners())
    {
    }

    /// <summary>For tests: keys the tests generate, in the same one-key-per-line format.</summary>
    internal ReleaseSignatureVerifier(string signersFile)
    {
        ArgumentNullException.ThrowIfNull(signersFile);

        List<TrustedKey> keys = [];
        foreach (string line in signersFile.Split('\n'))
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            keys.Add(ParseSignerLine(trimmed));
        }

        if (keys.Count == 0)
        {
            throw new InvalidOperationException("The release signers file holds no key.");
        }

        _trustedKeys = keys;
    }

    private static string ReadEmbeddedSigners()
    {
        using Stream stream = typeof(ReleaseSignatureVerifier).Assembly.GetManifestResourceStream(SignersResourceName)
            ?? throw new InvalidOperationException($"The embedded resource '{SignersResourceName}' is missing.");
        using StreamReader reader = new(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static TrustedKey ParseSignerLine(string line)
    {
        string[] fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Span<byte> blob = new byte[fields.Length > 1 ? fields[1].Length : 0];
        if (fields.Length < 2
            || fields[0] != KeyType
            || !Convert.TryFromBase64String(fields[1], blob, out int blobLength)
            || !TryParsePublicKey(blob[..blobLength], out TrustedKey? key))
        {
            throw new InvalidOperationException($"A release signers line is not a '{KeyType}' public key.");
        }

        return key;
    }

    /// <summary>string key type, string curve, string Q (uncompressed point), string application.</summary>
    private static bool TryParsePublicKey(ReadOnlySpan<byte> blob, [NotNullWhen(true)] out TrustedKey? key)
    {
        key = null;
        SshWireReader reader = new(blob);
        if (!reader.TryReadString(out ReadOnlySpan<byte> keyType)
            || !keyType.SequenceEqual(Encoding.ASCII.GetBytes(KeyType))
            || !reader.TryReadString(out ReadOnlySpan<byte> curve)
            || !curve.SequenceEqual(Encoding.ASCII.GetBytes(CurveName))
            || !reader.TryReadString(out ReadOnlySpan<byte> point)
            || point.Length != 1 + 2 * CoordinateBytes
            || point[0] != UncompressedPointPrefix
            || !reader.TryReadString(out ReadOnlySpan<byte> application)
            || !reader.IsAtEnd)
        {
            return false;
        }

        key = new TrustedKey(
            blob.ToArray(),
            point.Slice(1, CoordinateBytes).ToArray(),
            point.Slice(1 + CoordinateBytes, CoordinateBytes).ToArray(),
            application.ToArray());

        // Throws for a point that is not on the curve, so a broken pinned key fails at start.
        using ECDsa _ = key.CreatePublicKey();
        return true;
    }

    private TrustedKey? FindTrustedKey(ReadOnlySpan<byte> publicKey)
    {
        foreach (TrustedKey key in _trustedKeys)
        {
            if (publicKey.SequenceEqual(key.Blob))
            {
                return key;
            }
        }

        return null;
    }

    private static bool TryDearmor(string armored, [NotNullWhen(true)] out byte[]? blob)
    {
        blob = null;
        string text = armored.Trim();
        if (!text.StartsWith(ArmorBegin, StringComparison.Ordinal)
            || !text.EndsWith(ArmorEnd, StringComparison.Ordinal)
            || text.Length < ArmorBegin.Length + ArmorEnd.Length)
        {
            return false;
        }

        // OpenSSH wraps at 70 characters and its protocol text says 76, so any wrapping is read.
        string base64 = string.Concat(text[ArmorBegin.Length..^ArmorEnd.Length].Where(character => !char.IsWhiteSpace(character)));
        byte[] buffer = new byte[base64.Length];
        if (!Convert.TryFromBase64String(base64, buffer, out int length))
        {
            return false;
        }

        blob = buffer[..length];
        return true;
    }

    /// <summary>
    /// string type, string (mpint r, mpint s), byte flags, uint32 counter. Only the plain type: the
    /// WebAuthn variant is what a browser signs, never <c>ssh-keygen</c>.
    /// </summary>
    private static bool TryReadSkSignature(
        ReadOnlySpan<byte> signature, [NotNullWhen(true)] out byte[]? ecdsaSignature, out byte flags, out uint counter)
    {
        ecdsaSignature = null;
        flags = 0;
        counter = 0;

        SshWireReader reader = new(signature);
        if (!reader.TryReadString(out ReadOnlySpan<byte> signatureType)
            || !signatureType.SequenceEqual(Encoding.ASCII.GetBytes(KeyType))
            || !reader.TryReadString(out ReadOnlySpan<byte> scalars)
            || !reader.TryReadByte(out flags)
            || !reader.TryReadUInt32(out counter)
            || !reader.IsAtEnd)
        {
            return false;
        }

        byte[] fixedSize = new byte[2 * CoordinateBytes];
        SshWireReader scalarReader = new(scalars);
        if (!TryReadScalar(ref scalarReader, fixedSize.AsSpan(0, CoordinateBytes))
            || !TryReadScalar(ref scalarReader, fixedSize.AsSpan(CoordinateBytes))
            || !scalarReader.IsAtEnd)
        {
            return false;
        }

        ecdsaSignature = fixedSize;
        return true;
    }

    /// <summary>
    /// An SSH <c>mpint</c> (RFC 4251 §5) of a positive value below 2^256, written left-padded into
    /// 32 bytes. About half of all values carry a leading zero byte for the sign bit.
    /// </summary>
    private static bool TryReadScalar(ref SshWireReader reader, Span<byte> destination)
    {
        if (!reader.TryReadString(out ReadOnlySpan<byte> mpint) || mpint.IsEmpty || (mpint[0] & 0x80) != 0)
        {
            return false;
        }

        ReadOnlySpan<byte> magnitude = mpint.TrimStart((byte)0);
        if (magnitude.IsEmpty || magnitude.Length > CoordinateBytes)
        {
            return false;
        }

        destination.Clear();
        magnitude.CopyTo(destination[(CoordinateBytes - magnitude.Length)..]);
        return true;
    }

    /// <summary>
    /// What the key signed: SHA-256 of the application, the flags, the counter, then SHA-256 of the
    /// SSHSIG data ("SSHSIG", namespace, empty reserved, "sha256", SHA-256 of the message).
    /// </summary>
    private static byte[] AuthenticatorData(TrustedKey key, byte flags, uint counter, byte[] message)
    {
        using MemoryStream sshsigData = new();
        sshsigData.Write(Magic);
        WriteString(sshsigData, Encoding.ASCII.GetBytes(DesktopReleasePolicy.SignatureNamespace));
        WriteString(sshsigData, []);
        WriteString(sshsigData, Encoding.ASCII.GetBytes(MessageHashAlgorithm));
        WriteString(sshsigData, SHA256.HashData(message));

        using MemoryStream authenticatorData = new();
        authenticatorData.Write(SHA256.HashData(key.Application));
        authenticatorData.WriteByte(flags);
        Span<byte> counterBytes = stackalloc byte[sizeof(uint)];
        BinaryPrimitives.WriteUInt32BigEndian(counterBytes, counter);
        authenticatorData.Write(counterBytes);
        authenticatorData.Write(SHA256.HashData(sshsigData.ToArray()));
        return authenticatorData.ToArray();
    }

    private static void WriteString(MemoryStream stream, ReadOnlySpan<byte> value)
    {
        Span<byte> length = stackalloc byte[sizeof(uint)];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)value.Length);
        stream.Write(length);
        stream.Write(value);
    }

    private static Result Refused(string reason) => Result.Failure(DomainErrors.AppUpdate.SignatureInvalid(reason));

    private sealed record TrustedKey(byte[] Blob, byte[] X, byte[] Y, byte[] Application)
    {
        public ECDsa CreatePublicKey() => ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = X, Y = Y }
        });
    }
}
