using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.API.Features.Translations;

/// <summary>
/// A page of a row's history as read, with the row's state its links depend on, so the Contracts DTO stays
/// free of it.
/// </summary>
internal sealed record TranslationHistoryPage(
    PaginationResponse<TranslationHistoryEntryResponse> Page,
    TranslationStatus Status,
    bool IsRemoved);
