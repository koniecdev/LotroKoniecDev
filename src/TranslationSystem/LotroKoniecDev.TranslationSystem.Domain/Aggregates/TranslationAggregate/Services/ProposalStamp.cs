namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Services;

/// <summary>
/// The one test of spec 0014, "The deploy window": did the previous app revision write this row since
/// the proposal-aware revision last did? The domain, the link factory, the list and #1388 all call it,
/// so they never disagree. The previous revision does not map the stamp, so its writes move only
/// <c>UpdatedAt</c>.
/// </summary>
public static class ProposalStamp
{
    /// <summary>
    /// A stamp that differs from <paramref name="updatedAt"/>, or no stamp on a row with Polish. A row
    /// with no Polish and no stamp is never out of step: there is nothing to reconcile.
    /// </summary>
    public static bool IsOutOfStep(DateTimeOffset? stampAt, DateTimeOffset updatedAt, bool hasTranslatedText) =>
        stampAt is { } stamp ? stamp != updatedAt : hasTranslatedText;
}
