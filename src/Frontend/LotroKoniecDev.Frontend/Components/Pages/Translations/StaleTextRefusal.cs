using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;

namespace LotroKoniecDev.Frontend.Components.Pages.Translations;

/// <summary>
/// What the editor and the list show after the API refused a save because the row no longer shows the text
/// the page did (#1589).
/// </summary>
internal static class StaleTextRefusal
{
    /// <summary>
    /// The row to show, with its text and its tag from one read. The row read before the save is enough when
    /// its text already was another one. Otherwise someone saved after that read, so it is read again.
    /// </summary>
    /// <returns><c>null</c> when that second read fails.</returns>
    public static async Task<TranslationDetailResponse?> FindRowToShowAsync(
        TranslationDetailResponse readBeforeTheSave,
        string? seenTextTag,
        Func<Task<ApiResult<TranslationDetailResponse>>> readAgainAsync)
    {
        ArgumentNullException.ThrowIfNull(readBeforeTheSave);
        ArgumentNullException.ThrowIfNull(readAgainAsync);

        if (!string.Equals(readBeforeTheSave.TranslatedTextETag, seenTextTag, StringComparison.Ordinal))
        {
            return readBeforeTheSave;
        }

        ApiResult<TranslationDetailResponse> readAgain = await readAgainAsync();
        return readAgain.IsSuccess ? readAgain.Value : null;
    }
}
