namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Services;

/// <summary>
/// What a copy into identical rows would write (#1648).
/// </summary>
/// <param name="Rows">Every row, empty or a draft.</param>
/// <param name="Drafts">The drafts among them. Each one costs an overwrite too (ADR-0072).</param>
public readonly record struct RowsToFillCount(int Rows, int Drafts);
