using System.Globalization;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;

namespace LotroKoniecDev.Frontend.Components.Pages.Translations;

/// <summary>
/// A place where this frontend assumes something about the API's URLs, a limited exception to ADR-0041, like
/// <c>CatalogEntryDetailUri</c>. The editor's <c>/editor/{id}</c> route and the list's save form hand over an id,
/// not a link (#1588), and the service document has no templated per-row rel. It would break if the
/// <c>translations</c> link gained a query string.
/// </summary>
internal static class TranslationDetailUri
{
    public static string For(string collectionHref, TranslationId id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(collectionHref);

        return string.Create(CultureInfo.InvariantCulture, $"{collectionHref.TrimEnd('/')}/{id.Value}");
    }
}
