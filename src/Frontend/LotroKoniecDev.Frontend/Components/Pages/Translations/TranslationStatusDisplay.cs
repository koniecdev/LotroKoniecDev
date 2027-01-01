using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;

namespace LotroKoniecDev.Frontend.Components.Pages.Translations;

/// <summary>
/// <see cref="TranslationStatus.Unset"/> is never stored; it falls back to the neutral "unknown" badge.
/// </summary>
internal static class TranslationStatusDisplay
{
    /// <summary>
    /// An approved row with a newer waiting proposal (spec 0014; wiki <c>Mechanizm-diff</c>). Not a status:
    /// the row stays approved and its live text stays in the game.
    /// </summary>
    public const string ChangeWaitingLabel = "Poprawka czeka";

    public const string ChangeWaitingBadgeClass = "badge-info";

    /// <summary>A row with nothing in the game whose last text was sent back. Also the filter for both labels.</summary>
    public const string RejectedLabel = "Odrzucone";

    /// <summary>The approved text stays, and a newer one was sent back.</summary>
    public const string ChangeRejectedLabel = "Poprawka odrzucona";

    public const string RejectedBadgeClass = "badge-danger";

    /// <summary>In the order they are shown.</summary>
    public static IReadOnlyList<TranslationStatus> FilterableStatuses { get; } =
    [
        TranslationStatus.Untranslated,
        TranslationStatus.Draft,
        TranslationStatus.Approved,
        TranslationStatus.NeedsReview,
        TranslationStatus.NothingToTranslate
    ];

    public static string Label(TranslationStatus status) => status switch
    {
        TranslationStatus.Untranslated => "Nieprzetłumaczone",
        TranslationStatus.Draft => "Wersja robocza",
        TranslationStatus.Approved => "Zatwierdzone",
        TranslationStatus.NeedsReview => "Do ponownego sprawdzenia",
        TranslationStatus.NothingToTranslate => "Nie do tłumaczenia",
        _ => "Nieznany"
    };

    public static string BadgeClass(TranslationStatus status) => status switch
    {
        TranslationStatus.Approved => "badge-success",
        TranslationStatus.Draft => "badge-warning",
        TranslationStatus.NeedsReview => "badge-danger",
        _ => "badge-neutral"
    };
}
