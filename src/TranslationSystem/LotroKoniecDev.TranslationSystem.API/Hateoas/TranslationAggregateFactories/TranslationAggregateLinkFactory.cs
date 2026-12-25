using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.Hateoas.LinkFactories;
using LotroKoniecDev.TranslationSystem.API.Features.Translations;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;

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
        TranslationStatus status,
        bool isRemoved,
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

        // Before the return below: a row that takes no Polish any more still has its history (spec 0014).
        links.AddIfPresent(await _linkFactory.CreateAsync(
            endpoint: nameof(ListTranslationHistory),
            rel: Rels.History,
            method: HttpMethods.Get,
            values: new { id = id.Value }));

        // A soft-removed row can be neither edited nor approved (spec 0001), and a row with nothing to translate
        // takes no Polish (#1421). The website tells the two apart by the row's status
        // (ApiProblemCopy.ReadOnlyRowRefusal), so a new state rule here changes that copy.
        if (isRemoved || status is TranslationStatus.NothingToTranslate)
        {
            return links;
        }

        links.AddIfPresent(await _linkFactory.CreateAsync(
            endpoint: nameof(SaveTranslatedText),
            rel: Rels.Upsert,
            method: HttpMethods.Put,
            values: new { id = id.Value }));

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
        bool isLive,
        TranslationStatus status,
        bool isRemoved,
        bool callerIsAdmin)
    {
        List<LinkDto> links = [];

        bool approvable = outcome is TranslationProposalOutcome.Waiting
            || outcome is TranslationProposalOutcome.Approved && (!isLive || status is TranslationStatus.NeedsReview);

        // ILinkFactory checks the approve policy (#608); the role check only saves work, as on the row. When
        // #1368 lets a reviewer approve, it changes this check with the policy.
        if (callerIsAdmin && approvable && !isRemoved)
        {
            links.AddIfPresent(await _linkFactory.CreateAsync(
                endpoint: nameof(ApproveTranslation),
                rel: Rels.Approve,
                method: HttpMethods.Post,
                values: new { id = translationId.Value }));
        }

        return links;
    }

    public async ValueTask AttachListItemLinksAsync(
        TranslationListItemResponse item,
        bool callerIsTranslator,
        bool callerIsAdmin)
    {
        item.Links = await CreateTranslationLinksAsync(item.Id, item.Status, isRemoved: false, callerIsTranslator);

        if (item.ProposalToApprove is { } proposal)
        {
            // The proposal to approve is the waiting one or the live one, never an older one.
            proposal.Links = await CreateProposalLinksAsync(
                item.Id,
                proposal.Outcome,
                isLive: proposal.Outcome is TranslationProposalOutcome.Approved,
                item.Status,
                isRemoved: false,
                callerIsAdmin);
        }
    }

    public async ValueTask<List<LinkDto>> CreateSameSourceTextLinksAsync(
        TranslationId id,
        int fillableIdenticalCount)
    {
        List<LinkDto> links = [];

        if (fillableIdenticalCount > 0)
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
