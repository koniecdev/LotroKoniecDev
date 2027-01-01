namespace LotroKoniecDev.TranslationSystem.Contracts.Translations;

/// <summary>
/// <c>Requested</c> counts distinct rows: only the first item for a row counts. A row is skipped when its id is
/// unknown, the proposal is not the one waiting (a repeat included, where the first reason stays), the row was
/// removed, or the caller wrote the text. <c>SkippedOwn</c> is that last part of <c>Skipped</c>.
/// <c>Rejected + Skipped == Requested</c> always holds.
/// </summary>
public sealed record BulkRejectTranslationProposalsResponse(int Requested, int Rejected, int Skipped, int SkippedOwn);
