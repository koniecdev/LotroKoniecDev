using System.Globalization;
using LotroKoniecDev.Frontend.Infrastructure.PageAddresses;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Primitives;

namespace LotroKoniecDev.Frontend.Components.Pages.Catalog;

/// <summary>
/// The filters, the sort and the page of the catalog list (spec 0008), read from the page's address and written
/// back into its links. Every option is read as text, so a value that cannot be read falls back to its default
/// instead of failing the page (#1356). For the API it only fills the request records.
/// </summary>
public sealed record CatalogListQuery
{
    /// <summary>Must be one of <see cref="PageSizeOptions"/>.</summary>
    internal const int DefaultPageSize = 50;

    internal const string PagePath = "/catalog";
    internal const string KindName = "kind";
    internal const string CategoryName = "category";
    internal const string SearchName = "search";
    internal const string ProgressName = "progress";
    internal const string SortName = "sort";
    internal const string PageName = "page";
    internal const string PageSizeName = "pageSize";

    /// <summary>The two values of <c>aria-sort</c>.</summary>
    internal const string Ascending = "ascending";

    internal const string Descending = "descending";

    /// <summary>The key the default order starts with, so a sort by it alone is the default order.</summary>
    private const string DefaultSortKey = CatalogEntrySortKeys.Category;

    private const string DescendingSuffix = ":desc";

    private static readonly IReadOnlyList<string> SortKeys =
    [
        CatalogEntrySortKeys.Name,
        CatalogEntrySortKeys.Category,
        CatalogEntrySortKeys.Level,
        CatalogEntrySortKeys.Progress
    ];

    private readonly string _sortKey;
    private readonly bool _sortsDescending;

    /// <summary>Every value stays inside the API's range of 1-100.</summary>
    internal static IReadOnlyList<int> PageSizeOptions { get; } = [25, 50, 100];

    /// <summary>
    /// Never blank. A kind the page does not know stays as the address wrote it, because kinds are data
    /// (ADR-0086 §7).
    /// </summary>
    public string Kind { get; }

    /// <summary>A whole name from the category list.</summary>
    public string? Category { get; private init; }

    public string? Search { get; }

    public CatalogEntryProgressFilter? Progress { get; }

    /// <summary>For the API and the page's address. Null means the default order.</summary>
    public string? Sort => SortText(_sortKey, _sortsDescending);

    public int Page { get; private init; }

    public int PageSize { get; }

    /// <summary>The kind is no filter: the list always shows one.</summary>
    public bool HasFilters => Category is not null || Search is not null || Progress is not null;

    /// <summary>Another list, so it starts at the first page.</summary>
    public CatalogListQuery WithoutCategory() => this with { Category = null, Page = 1 };

    public ListCatalogEntriesRequest ToListRequest() =>
        new(Kind, Category, Search, Progress, Sort, Page, PageSize);

    public ListCatalogCategoriesRequest ToCategoriesRequest() => new(Kind);

    /// <summary>For the pager: the same list on another page.</summary>
    public string ToPageRelativeUri(int page) => ToRelativeUri(Sort, page);

    /// <summary>
    /// For a column header: up on the first click, and the other way when the list is already sorted by it. A new
    /// order starts at the first page.
    /// </summary>
    public string ToSortRelativeUri(string sortKey) =>
        ToRelativeUri(SortText(sortKey, descending: sortKey == _sortKey && !_sortsDescending), page: 1);

    /// <summary>
    /// Adds the list's state to the address of a page opened from it, so that page can lead back to the same list
    /// (#371). The kind stays out: that address names it already.
    /// </summary>
    public string AddStateTo(string uri) => QueryHelpers.AddQueryString(uri, StateParameters(Sort, Page));

    /// <summary>The value of <c>aria-sort</c>, or null for a column the list is not sorted by.</summary>
    public string? AriaSortOf(string sortKey) =>
        sortKey != _sortKey ? null : _sortsDescending ? Descending : Ascending;

    public static CatalogListQuery From(
        string? kind,
        string? category,
        string? search,
        string? progress,
        string? sort,
        string? page,
        string? pageSize)
    {
        (string sortKey, bool sortsDescending) = ParseSort(sort);

        return new CatalogListQuery(
            ParseKind(kind),
            TextOrNull(category),
            TextOrNull(search),
            ParseProgress(progress),
            sortKey,
            sortsDescending,
            ParseNumber(page) is { } pageNumber && pageNumber > 1 ? pageNumber : 1,
            ParseNumber(pageSize) is { } size && PageSizeOptions.Contains(size) ? size : DefaultPageSize);
    }

    /// <summary>Reads the state that <see cref="AddStateTo"/> wrote into a page's address.</summary>
    public static CatalogListQuery FromPageQuery(string kind, string uri)
    {
        Dictionary<string, StringValues> query = PageQuery.Read(uri);

        return From(
            kind,
            PageQuery.FirstValue(query, CategoryName),
            PageQuery.FirstValue(query, SearchName),
            PageQuery.FirstValue(query, ProgressName),
            PageQuery.FirstValue(query, SortName),
            PageQuery.FirstValue(query, PageName),
            PageQuery.FirstValue(query, PageSizeName));
    }

    private CatalogListQuery(
        string kind,
        string? category,
        string? search,
        CatalogEntryProgressFilter? progress,
        string sortKey,
        bool sortsDescending,
        int page,
        int pageSize)
    {
        Kind = kind;
        Category = category;
        Search = search;
        Progress = progress;
        _sortKey = sortKey;
        _sortsDescending = sortsDescending;
        Page = page;
        PageSize = pageSize;
    }

    private string ToRelativeUri(string? sort, int page)
    {
        string uri = Kind == CatalogKindDisplay.Default
            ? PagePath
            : QueryHelpers.AddQueryString(PagePath, KindName, Kind);

        return QueryHelpers.AddQueryString(uri, StateParameters(sort, page));
    }

    /// <summary>
    /// The one writer of the list's state, so a new field reaches every address. It leaves the defaults out, so an
    /// address stays short.
    /// </summary>
    private Dictionary<string, string?> StateParameters(string? sort, int page)
    {
        Dictionary<string, string?> parameters = new();

        if (Category is not null)
        {
            parameters[CategoryName] = Category;
        }

        if (Search is not null)
        {
            parameters[SearchName] = Search;
        }

        if (Progress is { } progress)
        {
            parameters[ProgressName] = progress.ToString();
        }

        if (sort is not null)
        {
            parameters[SortName] = sort;
        }

        if (page > 1)
        {
            parameters[PageName] = page.ToString(CultureInfo.InvariantCulture);
        }

        if (PageSize != DefaultPageSize)
        {
            parameters[PageSizeName] = PageSize.ToString(CultureInfo.InvariantCulture);
        }

        return parameters;
    }

    private static string? SortText(string sortKey, bool descending) => (sortKey, descending) switch
    {
        (_, true) => sortKey + DescendingSuffix,
        (DefaultSortKey, false) => null,
        _ => sortKey
    };

    private static string ParseKind(string? kind) =>
        TextOrNull(kind) is { } text ? CatalogKindDisplay.FindKnown(text) ?? text : CatalogKindDisplay.Default;

    /// <summary>
    /// A filter's name, in any case. A number or a comma list, which <c>Enum.TryParse</c> would take, means no filter.
    /// </summary>
    private static CatalogEntryProgressFilter? ParseProgress(string? progress)
    {
        string? text = TextOrNull(progress);

        return Enum.GetValues<CatalogEntryProgressFilter>()
            .Where(filter => string.Equals(filter.ToString(), text, StringComparison.OrdinalIgnoreCase))
            .Select(filter => (CatalogEntryProgressFilter?)filter)
            .FirstOrDefault();
    }

    /// <summary>One key, with or without <c>:desc</c>. Anything else means the default order.</summary>
    private static (string Key, bool Descending) ParseSort(string? sort)
    {
        string text = TextOrNull(sort) ?? string.Empty;
        bool sortsDescending = text.EndsWith(DescendingSuffix, StringComparison.OrdinalIgnoreCase);
        string keyText = sortsDescending ? text[..^DescendingSuffix.Length] : text;

        return SortKeys.FirstOrDefault(key => string.Equals(key, keyText, StringComparison.OrdinalIgnoreCase)) is { } sortKey
            ? (sortKey, sortsDescending)
            : (DefaultSortKey, false);
    }

    private static int? ParseNumber(string? number) =>
        int.TryParse(number, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) ? parsed : null;

    private static string? TextOrNull(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
