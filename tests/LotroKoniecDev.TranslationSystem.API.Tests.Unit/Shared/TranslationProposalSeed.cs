using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Services;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared;

/// <summary>
/// The seed steps a handler test needs to give a row a waiting or a live proposal through the domain, as the
/// API does it (spec 0014). The row holds its proposals (ADR-0078), so a test reads them through the row.
/// </summary>
internal static class TranslationProposalSeed
{
    /// <summary>A seed save: it replaces the row's waiting proposal, as the save does.</summary>
    public static TranslationProposal Propose(Translation row, string text, TranslatorId author, DateTimeOffset at)
        => row.Propose(text, author, TranslationProposalOrigin.Save, null, at).Value;

    /// <summary>A seed approve of the row's waiting proposal, from a page that showed the row as it is.</summary>
    public static TranslationProposal ApproveWaiting(Translation row, TranslatorId approver, DateTimeOffset at)
    {
        TranslationProposal waiting = row.WaitingProposal
            ?? throw new InvalidOperationException("The arrange step found no waiting proposal to approve.");
        Result<TranslationApproval> approval = row.Approve(waiting.Id, row.UpdatedAt, approver, at);
        return approval.IsSuccess
            ? waiting
            : throw new InvalidOperationException($"The arrange step could not approve: {approval.Error.Code}.");
    }

    /// <summary>A save approved at once, so the row has a live text.</summary>
    public static TranslationProposal ProposeAndApprove(
        Translation row, string text, TranslatorId author, TranslatorId approver, DateTimeOffset savedAt, DateTimeOffset approvedAt)
    {
        Propose(row, text, author, savedAt);
        return ApproveWaiting(row, approver, approvedAt);
    }
}
