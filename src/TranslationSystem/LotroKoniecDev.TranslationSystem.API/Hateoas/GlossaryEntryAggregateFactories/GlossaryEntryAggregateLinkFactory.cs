using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.Hateoas.LinkFactories;
using LotroKoniecDev.TranslationSystem.API.Features.Glossary;
using LotroKoniecDev.TranslationSystem.Contracts.Glossary;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;

namespace LotroKoniecDev.TranslationSystem.API.Hateoas.GlossaryEntryAggregateFactories;

/// <summary>
/// No role checks of its own: <see cref="ILinkFactory"/> drops every link whose target would answer 401 or
/// 403 for this caller (ADR-0040). A listed entry is never removed, so there is no state rule either.
/// </summary>
internal sealed class GlossaryEntryAggregateLinkFactory : IGlossaryEntryAggregateLinkFactory
{
    private readonly ILinkFactory _linkFactory;

    public async ValueTask<List<LinkDto>> CreateEntryLinksAsync(GlossaryEntryId id)
    {
        List<LinkDto> links = [];

        links.AddIfPresent(await _linkFactory.CreateAsync(
            endpoint: nameof(ListGlossaryChanges),
            rel: Rels.History,
            method: HttpMethods.Get,
            values: new RouteValueDictionary(new ListGlossaryChangesRequest(EntryId: id.Value).ToQueryParameters())));

        links.AddIfPresent(await _linkFactory.CreateAsync(
            endpoint: nameof(UpdateGlossaryEntry),
            rel: Rels.Update,
            method: HttpMethods.Put,
            values: new { id = id.Value }));

        links.AddIfPresent(await _linkFactory.CreateAsync(
            endpoint: nameof(RemoveGlossaryEntry),
            rel: Rels.Delete,
            method: HttpMethods.Delete,
            values: new { id = id.Value }));

        return links;
    }

    public async ValueTask<List<LinkDto>> CreateCollectionLinksAsync()
    {
        List<LinkDto> links = [];

        links.AddIfPresent(await _linkFactory.CreateAsync(
            endpoint: nameof(ListGlossaryChanges),
            rel: Rels.History,
            method: HttpMethods.Get));

        links.AddIfPresent(await _linkFactory.CreateAsync(
            endpoint: nameof(CreateGlossaryEntry),
            rel: Rels.Create,
            method: HttpMethods.Post));

        links.AddIfPresent(await _linkFactory.CreateAsync(
            endpoint: nameof(ImportGlossaryEntries),
            rel: Rels.Import,
            method: HttpMethods.Post));

        return links;
    }

    public GlossaryEntryAggregateLinkFactory(ILinkFactory linkFactory)
    {
        _linkFactory = linkFactory;
    }
}
