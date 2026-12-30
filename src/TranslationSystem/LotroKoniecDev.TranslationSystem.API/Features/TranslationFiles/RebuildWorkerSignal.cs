namespace LotroKoniecDev.TranslationSystem.API.Features.TranslationFiles;

/// <summary>
/// What one write asks of the rebuild worker. The home page numbers are not named, because every round counts them.
/// </summary>
/// <param name="Language">The language whose file to rebuild, or <c>null</c> for none.</param>
/// <param name="CountsCatalog">Whether the write can change the progress of a catalog entry (#1968).</param>
internal readonly record struct RebuildWorkerSignal(string? Language, bool CountsCatalog);
