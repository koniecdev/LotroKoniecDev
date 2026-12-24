namespace LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;

/// <summary>
/// One enum, not an enum plus an "invalidated" flag, so a state like approved-and-invalidated cannot
/// exist (spec 0001, Q6). Invalidating a row moves it to <see cref="NeedsReview"/>.
/// </summary>
public enum TranslationStatus
{
    Unset,
    Untranslated,
    Draft,
    Approved,
    NeedsReview,

    /// <summary>
    /// The English has nothing to put into Polish, and the row has no Polish (#1421). Such a row is on no
    /// translator's list, counts in no progress number and takes no save.
    /// </summary>
    NothingToTranslate
}
