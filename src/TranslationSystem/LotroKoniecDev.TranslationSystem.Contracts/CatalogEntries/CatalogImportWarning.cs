namespace LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;

/// <summary>
/// One notice of a catalog import as data, so a client can say it in its own language (ADR-0044 §1).
/// </summary>
/// <param name="Code">One of <see cref="CatalogImportWarningCodes"/>. A client can meet a code it does not know.</param>
/// <param name="Message">The whole notice in English.</param>
/// <param name="File">The data file it is about, such as <c>quests.xml</c>.</param>
/// <param name="Count">How often it happened. <see langword="null"/> for a missing category list.</param>
/// <param name="FirstDid">
/// The id of the first record it happened in. <see langword="null"/> for a missing category list.
/// </param>
/// <param name="Details">
/// The files of the category list that the zip does not have, or the one unknown place. Empty for the other codes.
/// </param>
public sealed record CatalogImportWarning(
    string Code,
    string Message,
    string File,
    int? Count,
    int? FirstDid,
    IReadOnlyCollection<string> Details);
