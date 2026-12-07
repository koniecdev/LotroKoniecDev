using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace LotroKoniecDev.Tests.Unit.Shared;

/// <summary>
/// Writes release signatures the way <c>ssh-keygen -Y sign</c> does for a FIDO2 P-256 key (OpenSSH
/// PROTOCOL.sshsig and PROTOCOL.u2f), with a software key, so a test can make a valid one and break
/// exactly one part of it. The real keys' output is pinned by <c>DesktopReleaseSignatureGoldenCases</c>.
/// </summary>
internal sealed class ReleaseSignatureBuilder : IDisposable
{
    public const string KeyType = "sk-ecdsa-sha2-nistp256@openssh.com";

    public const string Application = "ssh:lotro-desktop-release";

    public const byte TouchAndPin = 0x05;

    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public byte[] PublicKeyBlob { get; }

    /// <summary>The key as one line of the signers file the verifier reads.</summary>
    public string SignersLine => $"{KeyType} {Convert.ToBase64String(PublicKeyBlob)} test-key";

    public string Sign(string text) => Armor(SignatureBlob(text, new SignatureParts()));

    public string Sign(string text, SignatureParts parts) => Armor(SignatureBlob(text, parts));

    /// <summary>The raw blob, for a test that cuts or extends it before <see cref="Armor"/>.</summary>
    public byte[] SignatureBlob(string text, SignatureParts parts)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(parts);

        byte[] message = Encoding.UTF8.GetBytes(text);
        byte[] sshsigData = Concat(
            "SSHSIG"u8.ToArray(),
            SshString(Encoding.ASCII.GetBytes(parts.Namespace)),
            SshString([]),
            SshString(Encoding.ASCII.GetBytes(parts.HashAlgorithm)),
            SshString(parts.HashAlgorithm == "sha512" ? SHA512.HashData(message) : SHA256.HashData(message)));

        byte[] counter = new byte[sizeof(uint)];
        BinaryPrimitives.WriteUInt32BigEndian(counter, parts.Counter);
        byte[] authenticatorData = Concat(
            SHA256.HashData(Encoding.ASCII.GetBytes(Application)),
            [parts.Flags],
            counter,
            SHA256.HashData(sshsigData));

        byte[] rs = _key.SignData(authenticatorData, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        byte[] r = rs[..32];
        byte[] s = rs[32..];
        byte[] scalars = parts.EncodeScalars is null
            ? Concat(SshString(Mpint(r)), SshString(Mpint(s)))
            : parts.EncodeScalars(r, s);

        byte[] signature = Concat(
            SshString(Encoding.ASCII.GetBytes(parts.SignatureType)),
            SshString(scalars),
            [parts.Flags],
            counter,
            parts.SignatureTrailer);

        return Concat(
            "SSHSIG"u8.ToArray(),
            [0, 0, 0, 1],
            SshString(parts.PublicKeyBlob ?? PublicKeyBlob),
            SshString(Encoding.ASCII.GetBytes(parts.Namespace)),
            SshString(parts.Reserved),
            SshString(Encoding.ASCII.GetBytes(parts.HashAlgorithm)),
            SshString(signature));
    }

    public static string Armor(byte[] blob)
    {
        string base64 = Convert.ToBase64String(blob);
        StringBuilder armored = new("-----BEGIN SSH SIGNATURE-----\n");
        for (int start = 0; start < base64.Length; start += 70)
        {
            armored.Append(base64.AsSpan(start, Math.Min(70, base64.Length - start))).Append('\n');
        }

        return armored.Append("-----END SSH SIGNATURE-----\n").ToString();
    }

    public static byte[] SshString(byte[] value)
    {
        byte[] length = new byte[sizeof(uint)];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)value.Length);
        return Concat(length, value);
    }

    /// <summary>The canonical <c>mpint</c>: no leading zeros, plus one zero byte when the top bit is set.</summary>
    public static byte[] Mpint(byte[] unsignedBigEndian)
    {
        byte[] magnitude = unsignedBigEndian.AsSpan().TrimStart((byte)0).ToArray();
        return magnitude.Length > 0 && (magnitude[0] & 0x80) != 0 ? Concat([0], magnitude) : magnitude;
    }

    public void Dispose() => _key.Dispose();

    public ReleaseSignatureBuilder()
    {
        ECParameters parameters = _key.ExportParameters(includePrivateParameters: false);
        byte[] point = Concat([0x04], parameters.Q.X!, parameters.Q.Y!);
        PublicKeyBlob = Concat(
            SshString(Encoding.ASCII.GetBytes(KeyType)),
            SshString("nistp256"u8.ToArray()),
            SshString(point),
            SshString(Encoding.ASCII.GetBytes(Application)));
    }

    private static byte[] Concat(params byte[][] parts)
    {
        byte[] result = new byte[parts.Sum(part => part.Length)];
        int offset = 0;
        foreach (byte[] part in parts)
        {
            part.CopyTo(result, offset);
            offset += part.Length;
        }

        return result;
    }
}

/// <summary>Every part a test may change; the defaults make a valid signature.</summary>
internal sealed record SignatureParts
{
    public byte Flags { get; init; } = ReleaseSignatureBuilder.TouchAndPin;

    public uint Counter { get; init; } = 7;

    public string Namespace { get; init; } = "lotro-desktop-release";

    public string HashAlgorithm { get; init; } = "sha256";

    public byte[] Reserved { get; init; } = [];

    public string SignatureType { get; init; } = ReleaseSignatureBuilder.KeyType;

    /// <summary>Another key's blob in place of the signer's, as a forger would claim.</summary>
    public byte[]? PublicKeyBlob { get; init; }

    /// <summary>Bytes after the counter, inside the signature string, where nothing may follow.</summary>
    public byte[] SignatureTrailer { get; init; } = [];

    /// <summary>Writes the inner (r, s) part from the raw 32-byte values, for the mpint edge cases.</summary>
    public Func<byte[], byte[], byte[]>? EncodeScalars { get; init; }
}
