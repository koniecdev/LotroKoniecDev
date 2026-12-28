using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;

namespace LotroKoniecDev.TranslationSystem.Contracts.Glossary;

/// <summary>
/// One entry of the glossary (spec 0024). An English term can have more than one entry, each with its own
/// note. A form sends <see cref="Version"/> back with <see cref="UpdateGlossaryEntryRequest"/>.
/// </summary>
public sealed record GlossaryEntryResponse(
    GlossaryEntryId Id,
    string EnglishTerm,
    string PolishTerm,
    string? Note,
    IReadOnlyList<string> OtherPolishForms,
    bool WarnsWhenMissing,
    int Version) : ILinksResponse
{
    public IReadOnlyCollection<LinkDto> Links { get; set; } = [];
}
