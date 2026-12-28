namespace LotroKoniecDev.TranslationSystem.Contracts.Translations;

/// <summary>
/// The values of <see cref="TranslationHistoryEntryResponse.Kind"/>. Strings, never an enum: the website's
/// enum reader fails the whole answer on a name it does not know, so a new kind would break the website of
/// the previous release (spec 0014).
/// </summary>
public static class TranslationHistoryEntryKinds
{
    /// <summary>The entry carries <see cref="TranslationHistoryEntryResponse.Proposal"/>.</summary>
    public const string Proposal = "proposal";
}
