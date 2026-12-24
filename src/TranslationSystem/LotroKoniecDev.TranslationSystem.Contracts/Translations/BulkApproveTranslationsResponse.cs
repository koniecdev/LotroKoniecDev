namespace LotroKoniecDev.TranslationSystem.Contracts.Translations;

/// <summary>
/// <c>Requested</c> counts distinct rows: only the first item for a row counts. A row is skipped when its
/// id is unknown, the proposal is not one it may take, the row changed since the list was loaded, the row
/// was removed, the text has another marker count than the current English (#1524) or the approve already
/// took effect (a retry).
/// <c>Approved + Skipped == Requested</c> always holds (#322).
/// </summary>
public sealed record BulkApproveTranslationsResponse(int Requested, int Approved, int Skipped);
