using LotroKoniecDev.Domain.Models;

namespace LotroKoniecDev.Application.Abstractions;

/// <summary>
/// The rows of a translation file that parsed, plus one warning per line that did not. A rejected
/// line is never dropped in silence (ADR-0042).
/// </summary>
/// <param name="Translations">The rows that parsed, sorted by file id and then gossip id.</param>
/// <param name="Warnings">
/// One entry per rejected line, up to a limit so a badly broken file cannot flood the console, and a
/// final "… and N more" entry once that limit is reached.
/// </param>
/// <param name="RejectedLineCount">
/// How many lines were rejected in total. Unlike <paramref name="Warnings"/> this is not limited, so
/// a caller can report the real scale of the problem.
/// </param>
public sealed record TranslationParseResult(
    IReadOnlyList<Translation> Translations,
    IReadOnlyList<string> Warnings,
    int RejectedLineCount)
{
    /// <summary>
    /// One entry per broken <c>#older</c> line, with the same limit and "… and N more" entry as
    /// <see cref="Warnings"/>. Kept apart because such a line rejects no row: it never counts in
    /// <see cref="RejectedLineCount"/> and never becomes the reason a file patched nothing.
    /// </summary>
    public IReadOnlyList<string> OlderDigestWarnings { get; init; } = [];
}
