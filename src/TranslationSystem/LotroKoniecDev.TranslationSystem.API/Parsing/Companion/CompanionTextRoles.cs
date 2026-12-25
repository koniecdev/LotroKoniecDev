using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.ValueObjects;

namespace LotroKoniecDev.TranslationSystem.API.Parsing.Companion;

/// <summary>
/// The fixed list of roles for quests (spec 0008). #365 adds the one that only deeds have. The catalog
/// stores these words, so a rename needs a new import of the kind.
/// </summary>
internal static class CompanionTextRoles
{
    public static readonly CatalogTextRole Name = CatalogTextRole.Create("Name").Value;
    public static readonly CatalogTextRole Description = CatalogTextRole.Create("Description").Value;
    public static readonly CatalogTextRole Bestowal = CatalogTextRole.Create("Bestowal").Value;
    public static readonly CatalogTextRole Objective = CatalogTextRole.Create("Objective").Value;
    public static readonly CatalogTextRole ObjectiveDialog = CatalogTextRole.Create("ObjectiveDialog").Value;
    public static readonly CatalogTextRole ObjectiveProgress = CatalogTextRole.Create("ObjectiveProgress").Value;
    public static readonly CatalogTextRole Billboard = CatalogTextRole.Create("Billboard").Value;

    /// <summary>
    /// The line said when the player leaves the instance, not the last words of the quest.
    /// </summary>
    public static readonly CatalogTextRole EndDialog = CatalogTextRole.Create("EndDialog").Value;

    /// <summary>
    /// What an NPC says about the quest after the player finished it.
    /// </summary>
    public static readonly CatalogTextRole CompletionComment = CatalogTextRole.Create("CompletionComment").Value;
}
