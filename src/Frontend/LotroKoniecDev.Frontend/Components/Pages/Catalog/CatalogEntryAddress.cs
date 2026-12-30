using System.Globalization;
using LotroKoniecDev.Frontend.Components.Pages.Editor;
using LotroKoniecDev.Frontend.Components.Pages.Translations;
using LotroKoniecDev.Frontend.Infrastructure.PageAddresses;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using Microsoft.AspNetCore.WebUtilities;

namespace LotroKoniecDev.Frontend.Components.Pages.Catalog;

/// <summary>
/// One catalog entry with the state of the catalog list the reader came from, and every address that carries both:
/// the entry's page, the editor of its texts and the way back to the list (#371). An entry is named by its kind and
/// its DID, because two kinds can share a DID (ADR-0086 §3).
/// </summary>
public sealed record CatalogEntryAddress : IEditorOrigin
{
    internal const string ApprovedName = "approved";
    internal const string SkippedName = "skipped";

    /// <summary>The entry page's note after "Zapisz i następny" or "Następny" passed the last text.</summary>
    internal const string LastTextName = "lastText";

    internal const string LastTextSavedValue = "saved";
    internal const string LastTextUnchangedValue = "unchanged";

    /// <summary>
    /// The editor's option for the entry its text was opened from. With it, the other options in that address are the
    /// catalog list's; without it, they are the translation list's.
    /// </summary>
    internal const string EntryName = "entry";

    private static readonly TranslationListQuery WholeTranslationList =
        TranslationListQuery.From(search: null, status: null, page: 1);

    private readonly CatalogListQuery _list;

    public string Kind => _list.Kind;

    public int Did { get; }

    /// <summary>The API matches a kind in any letter case, so a typed address may spell it differently.</summary>
    public bool Names(CatalogEntryMembershipResponse membership)
    {
        ArgumentNullException.ThrowIfNull(membership);

        return membership.Did == Did && string.Equals(membership.Kind, Kind, StringComparison.OrdinalIgnoreCase);
    }

    public string ToCatalogRelativeUri() => _list.ToPageRelativeUri(_list.Page);

    public string ToPageRelativeUri() =>
        _list.AddStateTo(
            string.Create(CultureInfo.InvariantCulture, $"{CatalogListQuery.PagePath}/{Uri.EscapeDataString(Kind)}/{Did}"));

    /// <summary>The redirect after an approve (#321). The counts ride in the address, as on the list (#322).</summary>
    public string ToPageRelativeUriWithApprovalResult(int approved, int skipped) =>
        QueryHelpers.AddQueryString(ToPageRelativeUri(), new Dictionary<string, string?>
        {
            [ApprovedName] = approved.ToString(CultureInfo.InvariantCulture),
            [SkippedName] = skipped.ToString(CultureInfo.InvariantCulture)
        });

    public string ToEditorRelativeUri(TranslationId id, string? place = null) =>
        _list.AddStateTo(QueryHelpers.AddQueryString(
            WholeTranslationList.ToEditorRelativeUri(id),
            EntryName,
            string.Create(CultureInfo.InvariantCulture, $"{Kind}/{Did}")));

    public string ToBackRelativeUri() => ToPageRelativeUri();

    public string ToBackRelativeUriAfterTheLast(bool saved) =>
        QueryHelpers.AddQueryString(
            ToPageRelativeUri(), LastTextName, saved ? LastTextSavedValue : LastTextUnchangedValue);

    /// <summary>An entry the reader did not reach through a list, so the way back opens the whole list of its kind.</summary>
    public static CatalogEntryAddress Of(string kind, int did) =>
        new(CatalogListQuery.FromPageQuery(kind, uri: string.Empty), did);

    /// <summary>
    /// The entry that the editor's address names, or null. A value that is not <c>kind/did</c> counts as absent, so
    /// the editor opens as from the translation list. A kind takes letters and digits only: a link is built from it,
    /// and a browser would resolve a kind of <c>..</c> into another address.
    /// </summary>
    public static CatalogEntryAddress? FromEditorUri(string uri)
    {
        string? entry = PageQuery.FirstValue(PageQuery.Read(uri), EntryName);

        return entry?.Split('/') is [{ Length: > 0 } kind, { } didText]
               && kind.All(char.IsAsciiLetterOrDigit)
               && int.TryParse(didText, NumberStyles.None, CultureInfo.InvariantCulture, out int did)
            ? new CatalogEntryAddress(CatalogListQuery.FromPageQuery(kind, uri), did)
            : null;
    }

    /// <param name="list">The list the reader came from. Its kind is the entry's, because a list shows one kind.</param>
    public CatalogEntryAddress(CatalogListQuery list, int did)
    {
        ArgumentNullException.ThrowIfNull(list);

        _list = list;
        Did = did;
    }
}
