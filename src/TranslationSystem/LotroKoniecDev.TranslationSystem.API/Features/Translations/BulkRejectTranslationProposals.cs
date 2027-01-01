using FluentValidation;
using FluentValidation.Results;
using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Enums;
using LotroKoniecDev.SharedKernel.Messaging;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.API.Auth;
using LotroKoniecDev.TranslationSystem.API.Auth.Provisioning;
using LotroKoniecDev.TranslationSystem.API.Common;
using LotroKoniecDev.TranslationSystem.API.Extensions;
using LotroKoniecDev.TranslationSystem.API.Features.Progress;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Repositories;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Services;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.Abstractions;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.API.Features.Translations;

/// <summary>
/// The many-row <see cref="RejectTranslationProposal"/> (#1345, spec 0014): each item names a row, the proposal the
/// page showed and its own reason. One bad reason refuses the whole request. A row whose text can no longer be
/// sent back is skipped, so there is no 404, 409 or 422 for a single row, and a retry reports the real state.
/// </summary>
internal sealed class BulkRejectTranslationProposals : IEndpoint
{
    internal sealed record Item(TranslationId TranslationId, TranslationProposalId ProposalId, string? Reason);

    internal sealed record Command(IReadOnlyList<Item> Items)
        : ICommand<Result<BulkRejectTranslationProposalsResponse>>;

    /// <summary>A reason has its own error codes, so its value object checks it in the handler.</summary>
    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            // The items are read only when there are not too many of them.
            ClassLevelCascadeMode = CascadeMode.Stop;

            RuleFor(command => command.Items)
                .NotEmpty()
                .WithMessage("At least one translation is required.");

            RuleFor(command => command.Items)
                .Must(items => items.Count <= BulkRejectTranslationProposalsRequest.MaxItems)
                .WithMessage($"A bulk reject carries at most {BulkRejectTranslationProposalsRequest.MaxItems} translations.");

            RuleForEach(command => command.Items)
                .Must(item => item.TranslationId != TranslationId.Empty && item.ProposalId != TranslationProposalId.Empty)
                .WithMessage("Each item needs the translation id and the proposal id.");
        }
    }

    internal sealed class Handler : ICommandHandler<Command, Result<BulkRejectTranslationProposalsResponse>>
    {
        private readonly IValidator<Command> _validator;
        private readonly ITranslationRepository _translationRepository;
        private readonly IUnitOfWork _unitOfWork;
        private readonly ITranslatorProvisioner _translatorProvisioner;
        private readonly IApplicationReadDbContext _readDbContext;
        private readonly TimeProvider _timeProvider;
        private readonly IPublicProgressRefreshScheduler _progressScheduler;

        public async ValueTask<Result<BulkRejectTranslationProposalsResponse>> Handle(
            Command command,
            CancellationToken cancellationToken)
        {
            ValidationResult validationResult = await _validator.ValidateAsync(command, cancellationToken);
            if (!validationResult.IsValid)
            {
                string message = string.Join("; ", validationResult.Errors.Select(failure => failure.ErrorMessage));
                return Result.Failure<BulkRejectTranslationProposalsResponse>(
                    new Error("Translations.Validation", message, TypeOfError.Validation));
            }

            List<CheckedItem> items = new(command.Items.Count);
            foreach (Item item in command.Items)
            {
                Result<TranslationRejectionReason> reasonResult = TranslationRejectionReason.Create(item.Reason);
                if (reasonResult.IsFailure)
                {
                    return Result.Failure<BulkRejectTranslationProposalsResponse>(reasonResult.Error);
                }

                items.Add(new CheckedItem(item.TranslationId, item.ProposalId, reasonResult.Value));
            }

            // Only the first item for a row counts, so Rejected + Skipped == Requested holds (INV-8.12).
            items = items.DistinctBy(item => item.TranslationId).ToList();

            Result<TranslatorId> provisionResult = await _translatorProvisioner.ProvisionCurrentAsync(cancellationToken);
            if (provisionResult.IsFailure)
            {
                return Result.Failure<BulkRejectTranslationProposalsResponse>(provisionResult.Error);
            }

            TranslatorId translatorId = provisionResult.Value;

            IReadOnlyList<Translation> rows = await _translationRepository.GetByIdsAsync(
                items.Select(item => item.TranslationId).ToList(), cancellationToken);
            Dictionary<TranslationId, Translation> rowsById = rows.ToDictionary(row => row.Id);

            DateTimeOffset now = _timeProvider.GetUtcNow();
            TranslationProposalId? firstRejectedId = null;
            int rejected = 0;
            int skippedOwn = 0;
            bool anyRepeat = false;
            foreach (CheckedItem item in items)
            {
                if (!rowsById.TryGetValue(item.TranslationId, out Translation? row))
                {
                    continue;
                }

                // Before the call, which sets it: a row that already shows this text as sent back is a repeat.
                anyRepeat |= row.RejectedProposalId == item.ProposalId;

                // No older proposal is read here, so the domain refuses a repeat as stale, and it is skipped too.
                Result<TranslationRejection> rejectResult = row.Reject(item.ProposalId, item.Reason, translatorId, now);
                if (rejectResult.IsFailure)
                {
                    skippedOwn += rejectResult.Error == DomainErrors.TranslationProposalEntity.OwnProposal ? 1 : 0;
                    continue;
                }

                firstRejectedId ??= item.ProposalId;
                rejected++;
            }

            if (firstRejectedId is { } verifyProposalId)
            {
                // One transaction, so one sent-back proposal tells whether a commit hidden by a fault landed.
                await _unitOfWork.SaveChangesInTransactionAsync(
                    verifyCancellationToken => _readDbContext.TranslationProposals
                        .AnyAsync(
                            proposal => proposal.Id == verifyProposalId
                                && proposal.Outcome == TranslationProposalOutcome.Rejected
                                && proposal.DecidedById == translatorId,
                            verifyCancellationToken),
                    cancellationToken);
            }

            // A repeat saves nothing, but the first attempt may have committed and failed before its signal.
            if (rejected > 0 || anyRepeat)
            {
                _progressScheduler.ScheduleRefresh();
            }

            int requested = items.Count;
            return Result.Success(new BulkRejectTranslationProposalsResponse(
                requested, rejected, requested - rejected, skippedOwn));
        }

        public Handler(
            IValidator<Command> validator,
            ITranslationRepository translationRepository,
            IUnitOfWork unitOfWork,
            ITranslatorProvisioner translatorProvisioner,
            IApplicationReadDbContext readDbContext,
            TimeProvider timeProvider,
            IPublicProgressRefreshScheduler progressScheduler)
        {
            _validator = validator;
            _translationRepository = translationRepository;
            _unitOfWork = unitOfWork;
            _translatorProvisioner = translatorProvisioner;
            _readDbContext = readDbContext;
            _timeProvider = timeProvider;
            _progressScheduler = progressScheduler;
        }

        private sealed record CheckedItem(
            TranslationId TranslationId,
            TranslationProposalId ProposalId,
            TranslationRejectionReason Reason);
    }

    public void MapEndpoint(IEndpointRouteBuilder endpointRouteBuilder)
    {
        endpointRouteBuilder.MapPost("/api/v1/translations/reject", async (
                BulkRejectTranslationProposalsRequest request,
                ICommandHandler<Command, Result<BulkRejectTranslationProposalsResponse>> handler,
                CancellationToken cancellationToken) =>
            {
                // A missing body leaves Items null, and a null item becomes an empty one; validation then
                // answers 400, never a 500.
                IReadOnlyList<BulkRejectTranslationProposalItem?> items = request.Items ?? [];
                Command command = new([
                    .. items.Select(item => item is null
                        ? new Item(TranslationId.Empty, TranslationProposalId.Empty, null)
                        : new Item(
                            TranslationId.FromValue(item.TranslationId),
                            TranslationProposalId.FromValue(item.ProposalId),
                            item.Reason))
                ]);

                Result<BulkRejectTranslationProposalsResponse> result = await handler.Handle(command, cancellationToken);

                return result.IsSuccess
                    ? Results.Ok(result.Value)
                    : Results.Problem(result.Error.ToProblemDetails());
            })
            .WithName(nameof(BulkRejectTranslationProposals))
            .WithTags("Translations")
            .RequireAuthorization(AuthorizationPolicies.RequireAdminRole)
            .Produces<BulkRejectTranslationProposalsResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }
}
