using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.Contracts.Glossary;

/// <summary>
/// One row of the glossary's history (spec 0024). <see cref="Before"/> is <c>null</c> for a new entry and
/// <see cref="After"/> for a removed one.
/// </summary>
public sealed record GlossaryChangeResponse(
    GlossaryChangeId Id,
    GlossaryEntryId EntryId,
    GlossaryChangeKind Kind,
    TranslatorSummaryResponse Author,
    DateTimeOffset ChangedAt,
    GlossaryEntryTextResponse? Before,
    GlossaryEntryTextResponse? After);
