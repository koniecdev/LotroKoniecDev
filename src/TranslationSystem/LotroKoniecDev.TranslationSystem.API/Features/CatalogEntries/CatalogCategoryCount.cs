namespace LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;

/// <summary>
/// How many entries of one kind and category have this level. A level below 1 is a code of the game.
/// </summary>
internal sealed record CatalogCategoryCount(string Kind, string Category, int? Level, int Entries);
