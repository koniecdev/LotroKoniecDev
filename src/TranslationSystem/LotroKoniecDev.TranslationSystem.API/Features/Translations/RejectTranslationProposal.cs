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
/// Sends the waiting proposal the reviewer saw back to its author, with a reason (#1345, spec 0014). The game's
/// file never changes: a live text stays live. A proposal that no longer waits is a 409, the caller's own text a
/// 403, a soft-removed row a 422. A repeat of the caller's own reject is a 204 that keeps the first reason.
/// </summary>
internal sealed class RejectTranslationProposal : IEndpoint
{
    internal sealed record Command(TranslationId Id, TranslationProposalId ProposalId, string? Reason) : ICommand<Result>;

    /// <summary>The reason has its own error codes, so its value object checks it in the handler.</summary>
    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(command => command.Id)
                .NotEqual(TranslationId.Empty)
                .WithMessage("The translation id is required.");

            RuleFor(command => command.ProposalId)
                .NotEqual(TranslationProposalId.Empty)
                .WithMessage("The proposal id is required.");
        }
    }

    internal sealed class Handler : ICommandHandler<Command, Result>
    {
        private readonly IValidator<Command> _validator;
        private readonly ITranslationRepository _translationRepository;
        private readonly IUnitOfWork _unitOfWork;
        private readonly ITranslatorProvisioner _translatorProvisioner;
        private readonly IApplicationReadDbContext _readDbContext;
        private readonly TimeProvider _timeProvider;
        private readonly IPublicProgressRefreshScheduler _progressScheduler;

        public async ValueTask<Result> Handle(Command command, CancellationToken cancellationToken)
        {
            ValidationResult validationResult = await _validator.ValidateAsync(command, cancellationToken);
            if (!validationResult.IsValid)
            {
                string message = string.Join("; ", validationResult.Errors.Select(failure => failure.ErrorMessage));
                return Result.Failure(new Error("Translations.Validation", message, TypeOfError.Validation));
            }

            Result<TranslationRejectionReason> reasonResult = TranslationRejectionReason.Create(command.Reason);
            if (reasonResult.IsFailure)
            {
                return reasonResult;
            }

            Maybe<Translation> translationMaybe = await _translationRepository.GetByIdAsync(command.Id, cancellationToken);
            if (translationMaybe.HasNoValue)
            {
                return Result.Failure(DomainErrors.TranslationEntity.NotFound(command.Id));
            }

            Translation translation = translationMaybe.Value;

            // Writes the reviewer's Translator row before the foreign key needs it (ADR-0004).
            Result<TranslatorId> provisionResult = await _translatorProvisioner.ProvisionCurrentAsync(cancellationToken);
            if (provisionResult.IsFailure)
            {
                return provisionResult;
            }

            TranslatorId translatorId = provisionResult.Value;

            // The row's load brings the waiting proposal, so only a late or a repeated request reads its own.
            TranslationProposal? decidedProposal = null;
            if (command.ProposalId != translation.WaitingProposalId)
            {
                decidedProposal = await _translationRepository.GetProposalAsync(
                    translation.Id, command.ProposalId, cancellationToken);
            }

            Result<TranslationRejection> rejectResult = translation.Reject(
                command.ProposalId, reasonResult.Value, translatorId, _timeProvider.GetUtcNow(), decidedProposal);
            if (rejectResult.IsFailure)
            {
                return rejectResult;
            }

            if (!rejectResult.Value.TookEffectBefore)
            {
                // When a fault hides whether the commit landed, the proposal's outcome tells: a plain retry would
                // meet the row it has just changed and answer 409.
                TranslationProposalId proposalId = command.ProposalId;
                await _unitOfWork.SaveChangesInTransactionAsync(
                    verifyCancellationToken => _readDbContext.TranslationProposals
                        .AnyAsync(
                            proposal => proposal.Id == proposalId
                                && proposal.Outcome == TranslationProposalOutcome.Rejected
                                && proposal.DecidedById == translatorId,
                            verifyCancellationToken),
                    cancellationToken);
            }

            // After a repeat too: the first attempt may have committed and failed before its signal.
            _progressScheduler.ScheduleRefresh();

            return Result.Success();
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
    }

    public void MapEndpoint(IEndpointRouteBuilder endpointRouteBuilder)
    {
        endpointRouteBuilder.MapPost("/api/v1/translations/{id:guid}/reject", async (
                Guid id,
                RejectTranslationProposalRequest request,
                ICommandHandler<Command, Result> handler,
                CancellationToken cancellationToken) =>
            {
                Command command = new(
                    TranslationId.FromValue(id), TranslationProposalId.FromValue(request.ProposalId), request.Reason);

                Result result = await handler.Handle(command, cancellationToken);

                return result.IsSuccess
                    ? Results.NoContent()
                    : Results.Problem(result.Error.ToProblemDetails());
            })
            .WithName(nameof(RejectTranslationProposal))
            .WithTags("Translations")
            .RequireAuthorization(AuthorizationPolicies.RequireAdminRole)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }
}
