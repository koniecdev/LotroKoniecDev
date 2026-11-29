namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Services;

/// <summary>
/// What an approve did. <see cref="TookEffectBefore"/> is a repeat of the caller's own approve that
/// already took effect, so nothing changed and nothing is saved (spec 0014, "Retries").
/// </summary>
public sealed record TranslationApproval(bool TookEffectBefore)
{
    public static TranslationApproval Repeat { get; } = new(true);
}
