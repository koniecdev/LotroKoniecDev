namespace LotroKoniecDev.TranslationSystem.API.Features.Translations;

/// <summary>
/// A Grafana rule matches the budget prefix (ADR-0072). The rule changes at the merge and watches prod too,
/// so it must match the old text until prod runs the new one (runbook, Observability). The daily report
/// counts an overwrite by its event id and its <c>TranslatorId</c> property.
/// </summary>
internal static class TranslationSaveBudgetLogText
{
    public const string OverwrittenPrefix = "Translation overwritten:";
    public const string BudgetPrefix = "Translation save budget:";

    public const string OverwrittenTemplate =
        OverwrittenPrefix
        + " translator {TranslatorId} replaced the Polish of ({FileId}, {GossipId}), previous status {PreviousStatus}, budgeted {Budgeted}";

    /// <summary>
    /// Starts with neither prefix above, so the Grafana rule does not count a fill (ADR-0072 amendment of
    /// 2026-11-27).
    /// </summary>
    public const string FilledTemplate =
        "Identical rows filled: translator {TranslatorId} copied the Polish of ({FileId}, {GossipId}) into {FilledCount} rows with the same English and no approved translation, {ReplacedDrafts} of them drafts, row saved {TranslationSaved}";

    /// <summary>
    /// A copy refused before it spent anything is the normal result of pressing the offered button, so it is
    /// Information and starts with neither prefix above (#977, ADR-0072 amendment of 2026-11-27).
    /// </summary>
    public const string FillRefusedTemplate =
        "Identical rows fill refused: translator {TranslatorId} needs {Needed} permits, {Used} used in the last {WindowHours} h, budget {Budget}, limit {Limit}";

    /// <summary>
    /// For the daily report, which counts the saves of each translator (ADR-0088). Starts with neither
    /// prefix above.
    /// </summary>
    public const string SavedTemplate =
        "Translation saved: translator {TranslatorId} saved the Polish of ({FileId}, {GossipId})";

    /// <summary>
    /// The normal result of two people on one row, so it is Information and starts with neither prefix above
    /// (#977, #1589).
    /// </summary>
    public const string StaleSaveRefusedTemplate =
        "Translation save refused: the text of ({FileId}, {GossipId}) changed after translator {TranslatorId} opened it";

    /// <summary>As <see cref="StaleSaveRefusedTemplate"/>, for a page drawn before the form carried the tag.</summary>
    public const string SaveWithNoTextTagRefusedTemplate =
        "Translation save refused: translator {TranslatorId} did not name the text of ({FileId}, {GossipId}) to replace";

    public const string BudgetTemplate =
        BudgetPrefix
        + " translator {TranslatorId}, budget {Budget}, outcome {Outcome}, {Count} with this save, limit {Limit} per {WindowHours} h";
}
