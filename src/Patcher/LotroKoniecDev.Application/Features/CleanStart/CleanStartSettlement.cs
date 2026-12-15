namespace LotroKoniecDev.Application.Features.CleanStart;

/// <summary>What the „Graj” after a clean start found in the game folder (spec 0022, R4).</summary>
public enum CleanStartSettlement
{
    NothingSetAside = 1,

    /// <summary>A program still holds the new file open for writing, so nothing changed.</summary>
    NotFinished,

    /// <summary>The launcher made no whole new file, so the old one is back, Polish and all.</summary>
    PutBack,

    /// <summary>The new file is the game's, and its patch state is cleared.</summary>
    Settled,

    /// <summary>As <see cref="Settled"/>, but the old file could not be deleted, so the next „Graj” deletes it.</summary>
    SettledOldFileKept
}
