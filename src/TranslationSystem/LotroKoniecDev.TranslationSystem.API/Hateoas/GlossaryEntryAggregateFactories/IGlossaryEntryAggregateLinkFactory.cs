using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;

namespace LotroKoniecDev.TranslationSystem.API.Hateoas.GlossaryEntryAggregateFactories;

internal interface IGlossaryEntryAggregateLinkFactory
{
    /// <summary>
    /// <c>history</c>, plus <c>update</c> and <c>delete</c> for a caller who may change the glossary.
    /// </summary>
    ValueTask<List<LinkDto>> CreateEntryLinksAsync(GlossaryEntryId id);

    /// <summary>
    /// <c>history</c>, plus <c>create</c> for a caller who may change the glossary and <c>import</c> for the admin.
    /// </summary>
    ValueTask<List<LinkDto>> CreateCollectionLinksAsync();
}
