using System.Globalization;
using LotroKoniecDev.Frontend.Components.Pages.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using Microsoft.AspNetCore.WebUtilities;

namespace LotroKoniecDev.Frontend.Components.Pages.Catalog;

/// <summary>
/// The addresses that name a catalog entry: always its kind and its DID, because two kinds can share a DID
/// (ADR-0086 §3). The kind comes from the API's answer, which has the stored spelling, never from an address a
/// reader typed.
/// </summary>
internal static class CatalogEntryAddress
{
    internal const string ApprovedName = "approved";
    internal const string SkippedName = "skipped";

    /// <summary>The editor's option for the entry its text was opened from. Nothing reads it until #371.</summary>
    internal const string EntryName = "entry";

    private static readonly TranslationListQuery WholeList = TranslationListQuery.From(search: null, status: null, page: 1);

    public static string PageOf(string kind, int did) =>
        string.Create(CultureInfo.InvariantCulture, $"{CatalogListQuery.PagePath}/{Uri.EscapeDataString(kind)}/{did}");

    /// <summary>The redirect after an approve (#321). The counts ride in the address, as on the list (#322).</summary>
    public static string PageWithApprovalResult(string kind, int did, int approved, int skipped) =>
        QueryHelpers.AddQueryString(PageOf(kind, did), new Dictionary<string, string?>
        {
            [ApprovedName] = approved.ToString(CultureInfo.InvariantCulture),
            [SkippedName] = skipped.ToString(CultureInfo.InvariantCulture)
        });

    public static string EditorOf(TranslationId textId, string kind, int did) =>
        QueryHelpers.AddQueryString(
            WholeList.ToEditorRelativeUri(textId),
            EntryName,
            string.Create(CultureInfo.InvariantCulture, $"{kind}/{did}"));
}
