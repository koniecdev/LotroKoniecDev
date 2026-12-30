using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Primitives;

namespace LotroKoniecDev.Frontend.Infrastructure.PageAddresses;

/// <summary>
/// The options in the address of one of our pages, for the types that read a page's state back from it (#1452).
/// </summary>
internal static class PageQuery
{
    /// <summary>
    /// Takes an absolute or a relative address. <see cref="Uri.Query"/> cannot read a relative one, and
    /// <see cref="QueryHelpers.ParseQuery"/> would keep a fragment.
    /// </summary>
    public static Dictionary<string, StringValues> Read(string uri)
    {
        ArgumentNullException.ThrowIfNull(uri);

        int fragmentStart = uri.IndexOf('#', StringComparison.Ordinal);
        string withoutFragment = fragmentStart < 0 ? uri : uri[..fragmentStart];
        int queryStart = withoutFragment.IndexOf('?', StringComparison.Ordinal);

        return QueryHelpers.ParseQuery(queryStart < 0 ? string.Empty : withoutFragment[queryStart..]);
    }

    /// <summary>
    /// The first value of a repeated name, as Blazor's query binding reads it. Joining the values would
    /// differ from the page itself: <c>page=2&amp;page=3</c> would read as "2,3", which is no number.
    /// </summary>
    public static string? FirstValue(Dictionary<string, StringValues> query, string name) =>
        query.TryGetValue(name, out StringValues values) && values.Count > 0 ? values[0] : null;
}
