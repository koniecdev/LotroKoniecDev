using System.Globalization;
using LotroKoniecDev.TranslationSystem.Contracts.Common;

namespace LotroKoniecDev.TranslationSystem.Contracts.Glossary;

/// <summary>
/// The options of the glossary's history (#1478). <see cref="EntryId"/> keeps the changes of one entry, also
/// of a removed one.
/// </summary>
public sealed record ListGlossaryChangesRequest(
    Guid? EntryId = null,
    int Page = ListGlossaryChangesRequest.FirstPage,
    int PageSize = ListGlossaryChangesRequest.DefaultPageSize)
{
    public const int FirstPage = 1;
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 100;

    public int Page { get; } = Math.Max(Page, FirstPage);

    public int PageSize { get; } = Math.Clamp(PageSize, 1, MaxPageSize);

    public IReadOnlyList<KeyValuePair<string, string?>> ToQueryParameters() => ToQueryParameters(Page);

    /// <summary>
    /// The same options for another page; the paging links use it.
    /// </summary>
    public IReadOnlyList<KeyValuePair<string, string?>> ToQueryParameters(int page)
    {
        List<KeyValuePair<string, string?>> parameters = [];

        if (EntryId is { } entryId)
        {
            parameters.Add(QueryParameter.Of(nameof(EntryId), entryId.ToString()));
        }

        parameters.Add(QueryParameter.Of(nameof(Page), page.ToString(CultureInfo.InvariantCulture)));
        parameters.Add(QueryParameter.Of(nameof(PageSize), PageSize.ToString(CultureInfo.InvariantCulture)));

        return parameters;
    }
}
