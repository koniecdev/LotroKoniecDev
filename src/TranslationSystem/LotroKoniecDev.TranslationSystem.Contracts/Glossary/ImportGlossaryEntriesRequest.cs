namespace LotroKoniecDev.TranslationSystem.Contracts.Glossary;

/// <summary>
/// The one-time load of the agreed terms (spec 0024). It adds all of them or none, and leaves out a pair the
/// glossary already has.
/// </summary>
public sealed record ImportGlossaryEntriesRequest(IReadOnlyList<CreateGlossaryEntryRequest> Entries)
{
    public const int MaxEntries = 1000;
}
