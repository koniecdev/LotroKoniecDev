namespace LotroKoniecDev.TranslationSystem.Persistence.Consts;

/// <summary>
/// One name for the EF configuration and the exception handler that answers a violation, so the two
/// cannot drift apart (owner decision of 2026-11-28, #1384).
/// </summary>
public static class GlossaryEntryIndexNames
{
    public const string OneEntryPerPair = "IX_GlossaryEntries_OneEntryPerPair";
}
