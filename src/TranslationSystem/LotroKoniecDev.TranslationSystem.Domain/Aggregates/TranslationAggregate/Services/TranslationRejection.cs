namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Services;

/// <summary>
/// What a reject did. <see cref="TookEffectBefore"/> is a repeat of the caller's own reject, so nothing changed
/// and the first reason stays (spec 0014, "Retries").
/// </summary>
public sealed record TranslationRejection(bool TookEffectBefore)
{
    public static TranslationRejection Repeat { get; } = new(true);
}
