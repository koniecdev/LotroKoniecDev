namespace LotroKoniecDev.TranslationSystem.Contracts.Hateoas;

public static class Rels
{
    public const string Self = "self";

    // Entry points, advertised by the discovery document. The names are a public contract (ADR-0041):
    // rename one and every client breaks.
    public const string TranslationFile = "translation-file";
    public const string Progress = "progress";
    public const string Translations = "translations";
    public const string TranslationStats = "translation-stats";
    public const string GameVersions = "game-versions";
    public const string Glossary = "glossary";
    public const string CatalogEntries = "catalog-entries";
    public const string CatalogCategories = "catalog-categories";

    /// <summary>
    /// The upload of a LOTRO Companion zip (spec 0008). It names the catalog, because <see cref="Import"/> on a
    /// game version is the upload of the game's texts.
    /// </summary>
    public const string CatalogImport = "catalog-import";

    /// <summary>
    /// Also the frontend's signed-in marker: its target needs only a login, so when
    /// <c>DiscoveryCache</c> does not see this rel for a signed-in user, it signs the session out.
    /// Tighten that endpoint's policy or rename this rel, and every user is signed out on the next page
    /// load. Change the frontend guard in the same commit.
    /// </summary>
    public const string ContributionDataExport = "contribution-data-export";

    // Translation aggregate actions
    public const string Upsert = "upsert";
    public const string Approve = "approve";

    /// <summary>On a waiting proposal: sends it back to its author with a reason (spec 0014).</summary>
    public const string Reject = "reject";

    /// <summary>
    /// The other live rows with exactly the same English text (#1347), without the rows with nothing to
    /// translate (#1421). "Text", because a translation's source also covers its args columns, and a later
    /// copy feature (TP-01) may need that full match.
    /// </summary>
    public const string SameSourceText = "same-source-text";

    /// <summary>
    /// Saves one text in a row and in every row with the same English and args that has no approved
    /// translation (#1587, #1648). It is on the <see cref="SameSourceText"/> panel, which knows whether such
    /// a row exists (ADR-0040 amendment).
    /// </summary>
    public const string FillIdentical = "fill-identical";

    /// <summary>
    /// What was saved before, newest first. On a translation: every proposal of the row, where a restore is the
    /// <see cref="Approve"/> link on an older approved one (#50). On the glossary: every change of it, and on an
    /// entry the changes of that entry (#1369).
    /// </summary>
    public const string History = "history";

    /// <summary>
    /// On a membership of a translation: the catalog entry that uses its text (spec 0008).
    /// </summary>
    public const string CatalogEntry = "catalog-entry";

    // Translation collection actions
    public const string BulkApprove = "bulk-approve";
    public const string BulkReject = "bulk-reject";

    // GameVersion aggregate actions
    public const string Register = "register";
    public const string Renumber = "renumber";
    public const string Delete = "delete";
    public const string Import = "import";

    // Glossary actions. An entry also has Delete and History, and the list has Import and History.
    public const string Create = "create";
    public const string Update = "update";

    // Collection / pagination navigation
    public const string FirstPage = "first-page";
    public const string PreviousPage = "previous-page";
    public const string NextPage = "next-page";
    public const string LastPage = "last-page";
}
