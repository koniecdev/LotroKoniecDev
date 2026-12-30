using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;

namespace LotroKoniecDev.Frontend.Components.Pages.Catalog;

internal sealed record CatalogEntrySection(string Heading, IReadOnlyList<CatalogTextSlotResponse> Slots);
