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
using LotroKoniecDev.TranslationSystem.API.Features.TranslationFiles;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Repositories;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Services;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.Abstractions;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.API.Features.Translations;

/// <summary>
/// Approves the proposal the reviewer saw (spec 0014): the waiting one, the live one of a row in "Do
/// ponownego sprawdzenia" (approve again), or an older approved one (a restore, #50). A row that changed
/// since the page was loaded, or any other proposal, is a 409; a repeat of the caller's own approve that
/// already took effect is a 204 that changes nothing. A soft-removed row, or one with no Polish, gives a 422.
/// A text whose marker count differs from the current English gives the save's 400 (#1524).
/// </summary>
internal sealed class ApproveTranslation : IEndpoint
{
    internal sealed record Command(TranslationId Id, TranslationProposalId ProposalId, DateTimeOffset UpdatedAt)
        : ICommand<Result>;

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

            RuleFor(command => command.UpdatedAt)
                .NotEqual(default(DateTimeOffset))
                .WithMessage("The translation's last change time that the page showed is required.");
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
        private readonly ITranslationFileRebuildScheduler _rebuildScheduler;

        public Handler(
            IValidator<Command> validator,
            ITranslationRepository translationRepository,
            IUnitOfWork unitOfWork,
            ITranslatorProvisioner translatorProvisioner,
            IApplicationReadDbContext readDbContext,
            TimeProvider timeProvider,
            ITranslationFileRebuildScheduler rebuildScheduler)
        {
            _validator = validator;
            _translationRepository = translationRepository;
            _unitOfWork = unitOfWork;
            _translatorProvisioner = translatorProvisioner;
            _readDbContext = readDbContext;
            _timeProvider = timeProvider;
            _rebuildScheduler = rebuildScheduler;
        }

        public async ValueTask<Result> Handle(Command command, CancellationToken cancellationToken)
        {
            ValidationResult validationResult = await _validator.ValidateAsync(command, cancellationToken);
            if (!validationResult.IsValid)
            {
                string message = string.Join("; ", validationResult.Errors.Select(failure => failure.ErrorMessage));
                return Result.Failure(new Error("Translations.Validation", message, TypeOfError.Validation));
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

            // The row's load brings only its waiting and its live proposal, so a restore reads the older one.
            TranslationProposal? olderProposal = null;
            if (command.ProposalId != translation.WaitingProposalId && command.ProposalId != translation.LiveProposalId)
            {
                olderProposal = await _translationRepository.GetProposalAsync(
                    translation.Id, command.ProposalId, cancellationToken);
            }

            Result<TranslationApproval> approveResult = translation.Approve(
                command.ProposalId,
                command.UpdatedAt,
                provisionResult.Value,
                _timeProvider.GetUtcNow(),
                olderProposal);
            if (approveResult.IsFailure)
            {
                return approveResult;
            }

            if (approveResult.Value.TookEffectBefore)
            {
                // Nothing to save, but the first attempt's process may have stopped before its rebuild ran.
                _rebuildScheduler.Schedule(SupportedLanguages.Polish);
                return Result.Success();
            }

            // When a fault hides whether the commit landed, the row's live pointer tells: a plain retry would
            // insert an approved copy again and fail on its key.
            TranslationId translationId = translation.Id;
            TranslationProposalId newLiveId = translation.LiveProposalId
                ?? throw new InvalidOperationException($"Translation {translationId} was approved but has no live proposal.");
            await _unitOfWork.SaveChangesInTransactionAsync(
                verifyCancellationToken => _readDbContext.Translations
                    .AnyAsync(row => row.Id == translationId && row.LiveProposalId == newLiveId, verifyCancellationToken),
                cancellationToken);

            // Scheduled, not awaited (PERF-04), so a client that disconnects cannot strand it.
            _rebuildScheduler.Schedule(SupportedLanguages.Polish);

            return Result.Success();
        }
    }

    public void MapEndpoint(IEndpointRouteBuilder endpointRouteBuilder)
    {
        endpointRouteBuilder.MapPost("/api/v1/translations/{id:guid}/approve", async (
                Guid id,
                ApproveTranslationRequest request,
                ICommandHandler<Command, Result> handler,
                CancellationToken cancellationToken) =>
            {
                Command command = new(
                    TranslationId.FromValue(id), TranslationProposalId.FromValue(request.ProposalId), request.UpdatedAt);

                Result result = await handler.Handle(command, cancellationToken);

                return result.IsSuccess
                    ? Results.NoContent()
                    : Results.Problem(result.Error.ToProblemDetails());
            })
            .WithName(nameof(ApproveTranslation))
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
