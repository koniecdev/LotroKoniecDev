namespace LotroKoniecDev.TranslationSystem.API.Parsing.Companion;

/// <summary>
/// Every kind of file the import can read (spec 0008).
/// </summary>
internal static class CompanionRecordMaps
{
    public static readonly IReadOnlyList<ICompanionRecordMap> All = [new QuestRecordMap(), new DeedRecordMap()];
}
