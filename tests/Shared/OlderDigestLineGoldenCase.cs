namespace LotroKoniecDev.Tests.Shared;

/// <summary>
/// The <c>#older</c> line of ADR-0047's amendment of 2026-12-19, pinned in both contexts: the TMS
/// serializer must write exactly <see cref="Lines"/>, and the patcher's parser must attach
/// <see cref="OlderDigests"/> to the row. Each side's own tests would stay green through a one-sided
/// change to the prefix, the separator or the place of the line.
/// </summary>
/// <remarks>
/// This file is linked into <c>Tests.Unit</c> and <c>TranslationSystem.API.Tests.Unit</c>. The row is the
/// "Manage Plugins" button of #1728.
/// </remarks>
public static class OlderDigestLineGoldenCase
{
    public const int FileId = 620757437;
    public const long GossipId = 19237534;
    public const string Content = "Panel Wtyczek";
    public const string SourceDigest = "3f9a1c0e7b2d4a55";

    public const string Lines =
        "620757437||19237534||Panel Wtyczek||NULL||NULL||1||3f9a1c0e7b2d4a55\r\n"
        + "#older||620757437||19237534||00112233445566ff||9c02e4d1a7f0b366\r\n";

    public static readonly string[] OlderDigests = ["00112233445566ff", "9c02e4d1a7f0b366"];
}
