namespace LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationProposalAggregate.Enums;

/// <summary>
/// Where a proposal came from (spec 0014). Every value exists from #1384 on, also those that later
/// tickets write: EF and the website's JSON reader fail on a name they do not know, so a value added
/// later would break the previous app revision (ADR-0073 §1).
/// </summary>
public enum TranslationProposalOrigin
{
    Unset,
    Save,
    PatternSave,
    AiDraft,
    IdenticalTextCopy,
    Backfill,
    OlderVersionPutBack,
    ApprovedAgain
}
