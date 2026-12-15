namespace LotroKoniecDev.Application.Features.CleanStart;

public enum EnglishRestoreOutcome
{
    NothingChanged = 1,

    /// <summary>The game file is gone, so the launcher makes a clean English one at its next start.</summary>
    Restored,

    /// <summary>The game had only the file set aside, so it went back, Polish and all.</summary>
    PutBack,

    /// <summary>The launcher's new file stays, and the old one is deleted.</summary>
    OldFileDeleted
}
