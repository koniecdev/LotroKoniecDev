using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.ValueObjects;

namespace LotroKoniecDev.TranslationSystem.API.Parsing.Companion;

/// <summary>
/// The records of <c>quests.xml</c>. Every place in the file that holds a text is counted in
/// <c>docs/knowledge-base/lotro-companion-data-model.md</c>.
/// </summary>
internal sealed class QuestRecordMap : ICompanionRecordMap
{
    private const string ObjectivesPrefix = "objectives/";
    private const string ProgressSuffix = "/@progressOverride";

    /// <summary>
    /// The name of a story line that many quests share, not a text of the quest (#386).
    /// </summary>
    private const string QuestArc = "@questArc";

    public string FileName => "quests.xml";

    public string RecordName => "quest";

    public CatalogKind Kind => CatalogKind.Quest;

    public string IdAttribute => "id";

    public string NameAttribute => "name";

    public string CategoryAttribute => "category";

    public string CategoryListName => "QuestCategory";

    public string? NoCategoryNumber => null;

    public long? NameGossipId => null;

    public CatalogTextRole? FindRole(string place, string value) => place switch
    {
        "@rawName" => CompanionTextRoles.Name,
        "@description" => CompanionTextRoles.Description,
        "bestower/@text" => CompanionTextRoles.Bestowal,
        "objectives/objective/@text" => CompanionTextRoles.Objective,
        "objectives/objective/@billboardOverride" => CompanionTextRoles.Billboard,
        "objectives/objective/dialog/@text" => CompanionTextRoles.ObjectiveDialog,
        "endDialog/@text" => CompanionTextRoles.EndDialog,
        "completionComment/text/@text" => CompanionTextRoles.CompletionComment,
        // More than 20 different elements carry a progress text, on several levels.
        _ when place.StartsWith(ObjectivesPrefix, StringComparison.Ordinal)
            && place.EndsWith(ProgressSuffix, StringComparison.Ordinal) => CompanionTextRoles.ObjectiveProgress,
        _ => null
    };

    public bool IsLeftOutOnPurpose(string place) => place is QuestArc;
}
