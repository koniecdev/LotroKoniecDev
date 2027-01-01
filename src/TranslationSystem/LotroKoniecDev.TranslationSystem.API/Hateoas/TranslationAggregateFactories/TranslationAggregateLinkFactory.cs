using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.Hateoas.LinkFactories;
using LotroKoniecDev.TranslationSystem.API.Features.Translations;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;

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
        bool isRemoved)
    {
        List<LinkDto> links = [];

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
        TranslatorId authorId,
        bool isLive,
        TranslationStatus status,
        bool isRemoved,
        TranslationLinkCaller caller)
    {
        List<LinkDto> links = [];

        // ILinkFactory checks the policy of each target (#608); the role check only saves work that would be
        // thrown away. When #1368 lets a reviewer approve and send back, it changes this check with the policies.
        if (!caller.IsAdmin || isRemoved)
        {
            return links;
        }

        bool approvable = outcome is TranslationProposalOutcome.Waiting
            || outcome is TranslationProposalOutcome.Approved && (!isLive || status is TranslationStatus.NeedsReview);

        if (approvable)
        {
            links.AddIfPresent(await _linkFactory.CreateAsync(
                endpoint: nameof(ApproveTranslation),
                rel: Rels.Approve,
                method: HttpMethods.Post,
                values: new { id = translationId.Value }));
        }

        if (outcome is TranslationProposalOutcome.Waiting
            && caller.TranslatorId is { } callerId
            && callerId != authorId)
        {
            links.AddIfPresent(await _linkFactory.CreateAsync(
                endpoint: nameof(RejectTranslationProposal),
                rel: Rels.Reject,
                method: HttpMethods.Post,
                values: new { id = translationId.Value }));
        }

        return links;
    }

    public async ValueTask AttachListItemLinksAsync(TranslationListItemResponse item, TranslationLinkCaller caller)
    {
        item.Links = await CreateTranslationLinksAsync(item.Id, item.Status, isRemoved: false);

        if (item.ProposalToApprove is { } proposal)
        {
            // The proposal to approve is the waiting one or the live one, never an older one.
            proposal.Links = await CreateProposalLinksAsync(
                item.Id,
                proposal.Outcome,
                proposal.Author.Id,
                isLive: proposal.Outcome is TranslationProposalOutcome.Approved,
                item.Status,
                isRemoved: false,
                caller);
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

    public async ValueTask<List<LinkDto>> CreateCollectionLinksAsync(TranslationLinkCaller caller)
    {
        List<LinkDto> links = [];

        if (caller.IsAdmin)
        {
            links.AddIfPresent(await _linkFactory.CreateAsync(
                endpoint: nameof(BulkApproveTranslations),
                rel: Rels.BulkApprove,
                method: HttpMethods.Post));

            links.AddIfPresent(await _linkFactory.CreateAsync(
                endpoint: nameof(BulkRejectTranslationProposals),
                rel: Rels.BulkReject,
                method: HttpMethods.Post));
        }

        return links;
    }
}
