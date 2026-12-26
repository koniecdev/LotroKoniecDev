using System.Buffers.Binary;

namespace LotroKoniecDev.Domain.Models;

/// <summary>
/// Finds the numbers that name a game font without Polish letters and puts the number of a font that has them in
/// their place (ADR-0083 §2). The game draws "?" for a letter that its font does not have.
/// </summary>
public static class GameFontRule
{
    private const int LayoutMarker = 0x22;

    private const int SharedStylesFileId = 0x22000002;

    private const int DeedLogFileId = 0x22000045;

    private const int DefaultFontFileId = 0x58000000;

    /// <summary>In a layout, the number of an element's font stands right after this property id.</summary>
    private const int ElementFontPropertyId = 0x6E9;

    /// <summary>The same for the font of a marked part of a text.</summary>
    private const int MarkedTextFontPropertyId = 0x47A;

    private const int FixedSys15 = 0x42000027;

    private const int LucidaConsole12 = 0x42000028;

    private const int VerdanaBold16 = 0x420000FD;

    private const int Verdana14 = 0x42000001;

    private const int Verdana16 = 0x42000018;

    /// <summary>Each font without Polish letters, with the font that takes its place.</summary>
    private static readonly Dictionary<int, int> NewFonts = new()
    {
        [VerdanaBold16] = Verdana16,
        [LucidaConsole12] = Verdana14,
        [FixedSys15] = Verdana14
    };

    /// <summary>
    /// The records that name a font without Polish letters today. Every game file has them, so a file that lists
    /// its records without one of these is damaged (ADR-0083 §5).
    /// </summary>
    public static IReadOnlyList<int> RequiredFileIds { get; } = [SharedStylesFileId, DeedLogFileId, DefaultFontFileId];

    public static bool CanNameFont(int fileId) => fileId >> 24 == LayoutMarker || fileId == DefaultFontFileId;

    /// <param name="fileId">The id of the record. A record that cannot name a font gives no change.</param>
    /// <param name="data">The whole record. It is never changed.</param>
    /// <param name="isListed">Whether the game file lists the font with this id.</param>
    public static GameFontChange Replace(int fileId, byte[] data, Func<int, bool> isListed)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(isListed);

        List<int> positions = FindFontsWithoutPolishLetters(fileId, data);

        // Only one number can be the default font, and nothing in the record says which one it is.
        if (fileId == DefaultFontFileId && positions.Count > 1)
        {
            return new GameFontChange(null, positions.Count);
        }

        byte[]? newData = null;
        int leftAloneCount = 0;

        foreach (int position in positions)
        {
            int newFont = NewFonts[ReadNumber(data, position)];

            if (!isListed(newFont))
            {
                leftAloneCount++;
                continue;
            }

            newData ??= [.. data];
            BinaryPrimitives.WriteInt32LittleEndian(newData.AsSpan(position), newFont);
        }

        return new GameFontChange(newData, leftAloneCount);
    }

    private static List<int> FindFontsWithoutPolishLetters(int fileId, byte[] data)
    {
        List<int> positions = [];

        if (!CanNameFont(fileId))
        {
            return positions;
        }

        // The numbers do not sit on a 4-byte grid, and an update moves them, so every byte is a possible start.
        for (int position = 0; position <= data.Length - sizeof(int); position++)
        {
            // A layout can hold the same four bytes by chance. The default font has no property id before it.
            if ((fileId == DefaultFontFileId || FollowsFontPropertyId(data, position))
                && NewFonts.ContainsKey(ReadNumber(data, position)))
            {
                positions.Add(position);
            }
        }

        return positions;
    }

    private static bool FollowsFontPropertyId(byte[] data, int position) =>
        position >= sizeof(int)
        && ReadNumber(data, position - sizeof(int)) is ElementFontPropertyId or MarkedTextFontPropertyId;

    private static int ReadNumber(byte[] data, int position) =>
        BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(position));
}
