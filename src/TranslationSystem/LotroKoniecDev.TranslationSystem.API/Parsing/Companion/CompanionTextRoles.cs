using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.ValueObjects;

namespace LotroKoniecDev.TranslationSystem.API.Parsing.Companion;

/// <summary>
/// The fixed list of roles for quests and deeds (spec 0008). The catalog stores these words, so a rename needs
/// a new import of the kind. A read finds an entry's own file by <c>Name</c>, so until that import a renamed
/// <c>Name</c> hides the texts the entry does not name (#1895).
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

    /// <summary>
    /// The story text of an objective, such as one page of a book. Only deeds have it.
    /// </summary>
    public static readonly CatalogTextRole LoreInfo = CatalogTextRole.Create("LoreInfo").Value;
}
