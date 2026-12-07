namespace LotroKoniecDev.Tests.Shared;

/// <summary>
/// Signatures that the two real hardware keys made (ADR-0080), so the verifier is proven on what
/// <c>ssh-keygen -Y sign</c> really writes, not only on what the tests' own builder writes.
/// </summary>
/// <remarks>
/// The maintainer made them on 2026-12-07 with each pinned key, a touch and the PIN:
/// <c>ssh-keygen -Y sign -f &lt;key&gt; -n lotro-desktop-release -O hashalg=sha256 fixture.sha256</c>.
/// The signed file is a SHA-256 file for version 0.0.0 with an all-zero hash: the app never installs
/// 0.0.0 and no file hashes to zeros, so these signatures can never approve a real release. Never
/// regenerate them with a software key; a new pair needs the real keys again.
/// </remarks>
public static class DesktopReleaseSignatureGoldenCases
{
    public const string SignedChecksumFile =
        "0000000000000000000000000000000000000000000000000000000000000000  LotroPoPolsku-Setup-0.0.0.exe\n";

    /// <summary>Its <c>s</c> is a 33-byte mpint: the case with the leading zero byte.</summary>
    public const string MainKeySignature =
        """
        -----BEGIN SSH SIGNATURE-----
        U1NIU0lHAAAAAQAAAJQAAAAic2stZWNkc2Etc2hhMi1uaXN0cDI1NkBvcGVuc3NoLmNvbQ
        AAAAhuaXN0cDI1NgAAAEEEMwgAUkikxR/mEGvlqMLQNc2zhY8fDhlF+ROiGjRhTYYUSldB
        rzFnO8uDyEZMcYH9VSeRtyKGInhHOnGyxVWY9AAAABlzc2g6bG90cm8tZGVza3RvcC1yZW
        xlYXNlAAAAFWxvdHJvLWRlc2t0b3AtcmVsZWFzZQAAAAAAAAAGc2hhMjU2AAAAeAAAACJz
        ay1lY2RzYS1zaGEyLW5pc3RwMjU2QG9wZW5zc2guY29tAAAASQAAACA/shUTtYKOqp9qt1
        5K3HF6xX42SqIwNpsctNI0eChQjAAAACEAipMoNQjy6gC1FQp54U/7fDHdkDMv5FrGDvYA
        kBsQiX4FAAAASQ==
        -----END SSH SIGNATURE-----

        """;

    public const string SpareKeySignature =
        """
        -----BEGIN SSH SIGNATURE-----
        U1NIU0lHAAAAAQAAAJQAAAAic2stZWNkc2Etc2hhMi1uaXN0cDI1NkBvcGVuc3NoLmNvbQ
        AAAAhuaXN0cDI1NgAAAEEEApV+a5G/nquTuj6xE0K/frnrf7p9PLLPueADNXFEbNcJZZAS
        cfVn8yP4yIEMNlbInqa8aoBEtwV2mQs7dwSLewAAABlzc2g6bG90cm8tZGVza3RvcC1yZW
        xlYXNlAAAAFWxvdHJvLWRlc2t0b3AtcmVsZWFzZQAAAAAAAAAGc2hhMjU2AAAAdwAAACJz
        ay1lY2RzYS1zaGEyLW5pc3RwMjU2QG9wZW5zc2guY29tAAAASAAAACAgEVwrzSJ7W9RiAL
        pahuGqi5N8x2kINHk1PieuSucIQgAAACBriQX7BubgrwzJLWh0o9bwaNjJ4qvO7it9eUNG
        BuxMMQUAAAAd
        -----END SSH SIGNATURE-----

        """;

    public static TheoryData<string> BothKeys => [MainKeySignature, SpareKeySignature];
}
