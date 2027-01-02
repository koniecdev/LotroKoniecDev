using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.ValueObjects;

namespace LotroKoniecDev.TranslationSystem.API.Parsing.Companion;

/// <summary>
/// The records of <c>deeds.xml</c>. Every place in the file that holds a text is counted in
/// <c>docs/knowledge-base/lotro-companion-data-model.md</c>.
/// </summary>
internal sealed class DeedRecordMap : ICompanionRecordMap
{
    private const string ObjectivesPrefix = "objectives/";
    private const string LoreSuffix = "/@loreInfo";
    private const string ProgressSuffix = "/@progressOverride";

    public string FileName => "deeds.xml";

    public string RecordName => "deed";

    public CatalogKind Kind => CatalogKind.Deed;

    public string IdAttribute => "id";

    public string NameAttribute => "name";

    public string CategoryAttribute => "category";

    public string CategoryListName => "DeedCategory";

    public string? NoCategoryNumber => null;

    public long? NameGossipId => null;

    public CatalogTextRole? FindRole(string place, string value) => place switch
    {
        "@rawName" => CompanionTextRoles.Name,
        "@description" => CompanionTextRoles.Description,
        "objectives/objective/@text" => CompanionTextRoles.Objective,
        "objectives/objective/@billboardOverride" => CompanionTextRoles.Billboard,
        "objectives/objective/@loreOverride" => CompanionTextRoles.LoreInfo,
        // Many different elements carry these two texts.
        _ when IsUnderObjectives(place, LoreSuffix) => CompanionTextRoles.LoreInfo,
        _ when IsUnderObjectives(place, ProgressSuffix) => CompanionTextRoles.ObjectiveProgress,
        _ => null
    };

    public bool IsLeftOutOnPurpose(string place) => false;

    private static bool IsUnderObjectives(string place, string suffix) =>
        place.StartsWith(ObjectivesPrefix, StringComparison.Ordinal) && place.EndsWith(suffix, StringComparison.Ordinal);
}
