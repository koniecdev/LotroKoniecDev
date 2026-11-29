using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.Hateoas.LinkFactories;
using LotroKoniecDev.TranslationSystem.API.Features.Translations;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationProposalAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.API.Hateoas.TranslationAggregateFactories;

internal sealed class TranslationAggregateLinkFactory : ITranslationAggregateLinkFactory
{
    private readonly ILinkFactory _linkFactory;

    public TranslationAggregateLinkFactory(ILinkFactory linkFactory)
    {
        _linkFactory = linkFactory;
    }

    public async ValueTask<List<LinkDto>> CreateTranslationLinksAsync(
        TranslationId id,
        bool isRemoved,
        bool isOutOfStep,
        bool callerIsTranslator)
    {
        List<LinkDto> links = [];

        // ILinkFactory already checks each target's policy (#608). This role check only saves work that
        // would be thrown away.
        if (!callerIsTranslator)
        {
            return links;
        }

        links.AddIfPresent(await _linkFactory.CreateAsync(
            endpoint: nameof(GetTranslation),
            rel: Rels.Self,
            method: HttpMethods.Get,
            values: new { id = id.Value }));

        // A soft-removed row can be neither edited nor approved (spec 0001).
        if (isRemoved)
        {
            return links;
        }

        // An upsert names the row in the body, so this is the collection PUT, not an item URL.
        if (!isOutOfStep)
        {
            links.AddIfPresent(await _linkFactory.CreateAsync(
                endpoint: nameof(UpsertTranslation),
                rel: Rels.Upsert,
                method: HttpMethods.Put));
        }

        links.AddIfPresent(await _linkFactory.CreateAsync(
            endpoint: nameof(ListSameSourceTextTranslations),
            rel: Rels.SameSourceText,
            method: HttpMethods.Get,
            values: new { id = id.Value }));

        return links;
    }

    public async ValueTask<List<LinkDto>> CreateProposalLinksAsync(
        TranslationId translationId,
        TranslationProposalOutcome outcome,
        TranslationStatus status,
        bool isRemoved,
        bool isOutOfStep,
        bool callerIsAdmin)
    {
        List<LinkDto> links = [];

        bool approvable = outcome is TranslationProposalOutcome.Waiting
            || outcome is TranslationProposalOutcome.Approved && status is TranslationStatus.NeedsReview;

        // ILinkFactory checks the approve policy (#608); the role check only saves work, as on the row. When
        // #1368 lets a reviewer approve, it changes this check with the policy.
        if (callerIsAdmin && approvable && !isRemoved && !isOutOfStep)
        {
            links.AddIfPresent(await _linkFactory.CreateAsync(
                endpoint: nameof(ApproveTranslation),
                rel: Rels.Approve,
                method: HttpMethods.Post,
                values: new { id = translationId.Value }));
        }

        return links;
    }

    public async ValueTask<List<LinkDto>> CreateSameSourceTextLinksAsync(
        TranslationId id,
        int emptyIdenticalCount,
        bool askedIsOutOfStep)
    {
        List<LinkDto> links = [];

        if (emptyIdenticalCount > 0 && !askedIsOutOfStep)
        {
            links.AddIfPresent(await _linkFactory.CreateAsync(
                endpoint: nameof(FillIdenticalTranslations),
                rel: Rels.FillIdentical,
                method: HttpMethods.Post,
                values: new { id = id.Value }));
        }

        return links;
    }

    public async ValueTask<List<LinkDto>> CreateCollectionLinksAsync(bool callerIsAdmin)
    {
        List<LinkDto> links = [];

        if (callerIsAdmin)
        {
            links.AddIfPresent(await _linkFactory.CreateAsync(
                endpoint: nameof(BulkApproveTranslations),
                rel: Rels.BulkApprove,
                method: HttpMethods.Post));
        }

        return links;
    }
}
