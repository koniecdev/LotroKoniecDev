using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.Hateoas.LinkFactories;
using LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;

namespace LotroKoniecDev.TranslationSystem.API.Hateoas.CatalogEntryAggregateFactories;

internal sealed class CatalogEntryAggregateLinkFactory : ICatalogEntryAggregateLinkFactory
{
    private readonly ILinkFactory _linkFactory;

    public ValueTask<List<LinkDto>> CreateCatalogEntryLinksAsync(string kind, int did) =>
        CreateEntryLinkAsync(Rels.Self, kind, did);

    public ValueTask<List<LinkDto>> CreateMembershipLinksAsync(string kind, int did) =>
        CreateEntryLinkAsync(Rels.CatalogEntry, kind, did);

    public async ValueTask<List<LinkDto>> CreateCategoryListLinksAsync(string? kind)
    {
        List<LinkDto> links = [];

        links.AddIfPresent(await _linkFactory.CreateAsync(
            endpoint: nameof(ListCatalogCategories),
            rel: Rels.Self,
            method: HttpMethods.Get,
            values: new { kind }));

        return links;
    }

    public CatalogEntryAggregateLinkFactory(ILinkFactory linkFactory)
    {
        _linkFactory = linkFactory;
    }

    private async ValueTask<List<LinkDto>> CreateEntryLinkAsync(string rel, string kind, int did)
    {
        List<LinkDto> links = [];

        links.AddIfPresent(await _linkFactory.CreateAsync(
            endpoint: nameof(GetCatalogEntry),
            rel: rel,
            method: HttpMethods.Get,
            values: new { kind, did }));

        return links;
    }
}
