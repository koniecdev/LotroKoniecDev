using System.Globalization;

namespace LotroKoniecDev.Frontend.Components.Pages.Catalog;

/// <summary>
/// The API address of one catalog entry, the second limited exception to ADR-0041 next to
/// <c>TranslationDetailUri</c>: the page's own address holds a kind and a DID, not a link, and the service
/// document has no templated link to one entry. It would break if the <c>catalog-entries</c> link gained a query
/// string.
/// </summary>
internal static class CatalogEntryDetailUri
{
    /// <param name="kind">
    /// Text from the reader's address, so it is escaped into one segment. Escaping leaves <c>.</c> and <c>..</c> as
    /// they are, but no address brings them here: Kestrel resolves them before it picks the page.
    /// </param>
    public static string For(string collectionHref, string kind, int did)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(collectionHref);
        ArgumentNullException.ThrowIfNull(kind);

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{collectionHref.TrimEnd('/')}/{Uri.EscapeDataString(kind)}/{did}");
    }
}
