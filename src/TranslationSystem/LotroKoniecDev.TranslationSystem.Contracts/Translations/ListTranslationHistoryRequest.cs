using System.Globalization;
using LotroKoniecDev.TranslationSystem.Contracts.Common;

namespace LotroKoniecDev.TranslationSystem.Contracts.Translations;

/// <summary>
/// The page of a row's history (#50, spec 0014). The API binds this record and every client builds the
/// address from it (#1478).
/// </summary>
public sealed record ListTranslationHistoryRequest(
    int Page = ListTranslationHistoryRequest.FirstPage,
    int PageSize = ListTranslationHistoryRequest.DefaultPageSize)
{
    public const int FirstPage = 1;
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;

    public int Page { get; } = Math.Max(Page, FirstPage);

    public int PageSize { get; } = Math.Clamp(PageSize, 1, MaxPageSize);

    public IReadOnlyList<KeyValuePair<string, string?>> ToQueryParameters() => ToQueryParameters(Page);

    /// <summary>The same options for another page; the paging links use it.</summary>
    public IReadOnlyList<KeyValuePair<string, string?>> ToQueryParameters(int page) =>
    [
        QueryParameter.Of(nameof(Page), page.ToString(CultureInfo.InvariantCulture)),
        QueryParameter.Of(nameof(PageSize), PageSize.ToString(CultureInfo.InvariantCulture))
    ];
}
