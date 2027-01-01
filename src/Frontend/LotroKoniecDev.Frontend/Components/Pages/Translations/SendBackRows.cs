using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;

namespace LotroKoniecDev.Frontend.Components.Pages.Translations;

/// <summary>
/// Reads the posted fields of the send-back page (#1345). The fields are keyed by the text and not by the row, so a
/// reason that the browser brings back on Back never lands on a newer text of the same row.
/// </summary>
internal static class SendBackRows
{
    /// <summary>The texts with a reason, in the order of the form. A text with an empty field stays as it is.</summary>
    public static IReadOnlyList<SendBackRow> From(
        IReadOnlyDictionary<Guid, string>? reasons,
        IReadOnlyDictionary<Guid, Guid>? rowIds,
        IReadOnlyDictionary<Guid, string>? rowNames) =>
        reasons is null
            ? []
            : [.. reasons
                .Where(reason => TranslationRejectionReasonText.Clean(reason.Value).Length > 0)
                .Select(reason => new SendBackRow(
                    reason.Key,
                    rowIds?.GetValueOrDefault(reason.Key) ?? Guid.Empty,
                    rowNames?.GetValueOrDefault(reason.Key) ?? string.Empty,
                    reason.Value))];
}
