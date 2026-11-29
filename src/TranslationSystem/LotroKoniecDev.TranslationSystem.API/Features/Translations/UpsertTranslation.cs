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
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Repositories;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationProposalAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationProposalAggregate.Repositories;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.Abstractions;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationProposalAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationProposalAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.API.Features.Translations;

/// <summary>
/// Adds the translator's Polish to an imported row as a waiting proposal (spec 0014). It never creates a
/// row: an unknown fragment is a 404. A save never changes what players get, so it schedules no rebuild.
/// Polish with a different number of placeholders than the English is refused (#1437). A plain translator
/// (neither Admin nor Reviewer) spends the per-account save budget of ADR-0072 first.
/// </summary>
internal sealed class UpsertTranslation : IEndpoint
{
    internal sealed record Command(int FileId, long GossipId, string TranslatedText)
        : ICommand<Result<TranslationDetailResponse>>;

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(command => command.FileId)
                .GreaterThan(0);

            RuleFor(command => command.GossipId)
                .GreaterThanOrEqualTo(0);

            RuleFor(command => command.TranslatedText)
                .MustBeAWritableTranslation();
        }
    }

    internal sealed class Handler : ICommandHandler<Command, Result<TranslationDetailResponse>>
    {
        private readonly IValidator<Command> _validator;
        private readonly ITranslationRepository _translationRepository;
        private readonly ITranslationProposalRepository _proposalRepository;
        private readonly IUnitOfWork _unitOfWork;
        private readonly ITranslatorProvisioner _translatorProvisioner;
        private readonly IApplicationReadDbContext _readDbContext;
        private readonly TimeProvider _timeProvider;
        private readonly TranslationSaveBudgetGate _saveBudgetGate;
        private readonly ILogger<Handler> _logger;

        public Handler(
            IValidator<Command> validator,
            ITranslationRepository translationRepository,
            ITranslationProposalRepository proposalRepository,
            IUnitOfWork unitOfWork,
            ITranslatorProvisioner translatorProvisioner,
            IApplicationReadDbContext readDbContext,
            TimeProvider timeProvider,
            TranslationSaveBudgetGate saveBudgetGate,
            ILogger<Handler> logger)
        {
            _validator = validator;
            _translationRepository = translationRepository;
            _proposalRepository = proposalRepository;
            _unitOfWork = unitOfWork;
            _translatorProvisioner = translatorProvisioner;
            _readDbContext = readDbContext;
            _timeProvider = timeProvider;
            _saveBudgetGate = saveBudgetGate;
            _logger = logger;
        }

        public async ValueTask<Result<TranslationDetailResponse>> Handle(Command command, CancellationToken cancellationToken)
        {
            ValidationResult validationResult = await _validator.ValidateAsync(command, cancellationToken);
            if (!validationResult.IsValid)
            {
                string message = string.Join("; ", validationResult.Errors.Select(failure => failure.ErrorMessage));
                return Result.Failure<TranslationDetailResponse>(new Error("Translations.Validation", message, TypeOfError.Validation));
            }

            Result<FragmentKey> keyResult = FragmentKey.Create(command.FileId, command.GossipId);
            if (keyResult.IsFailure)
            {
                return Result.Failure<TranslationDetailResponse>(keyResult.Error);
            }

            Maybe<Translation> translationMaybe = await _translationRepository.GetByFragmentKeyAsync(keyResult.Value, cancellationToken);
            if (translationMaybe.HasNoValue)
            {
                return Result.Failure<TranslationDetailResponse>(DomainErrors.TranslationEntity.NotFound(command.FileId, command.GossipId));
            }

            Translation translation = translationMaybe.Value;

            // Before the save permit, which commits on its own, so a refused save spends nothing (ADR-0072 §4).
            // That includes a row out of step (spec 0014, "The deploy window").
            Result writableResult = TranslationSaveBudgetGate.CheckWritable(translation, command.TranslatedText);
            if (writableResult.IsFailure)
            {
                return Result.Failure<TranslationDetailResponse>(writableResult.Error);
            }

            // Commits the caller's Translator row before the foreign key is written (ADR-0004).
            Result<TranslatorId> provisionResult = await _translatorProvisioner.ProvisionCurrentAsync(cancellationToken);
            if (provisionResult.IsFailure)
            {
                return Result.Failure<TranslationDetailResponse>(provisionResult.Error);
            }

            TranslatorId translatorId = provisionResult.Value;
            TranslationStatus previousStatus = translation.Status;

            // A row with Polish, live or waiting, keeps the overwrite budget's effect (ADR-0072, spec 0014).
            bool replacesPolish = translation.TranslatedText is not null;
            DateTimeOffset now = _timeProvider.GetUtcNow();

            Result budgetResult = await _saveBudgetGate.SpendAsync(
                _logger, translatorId, TranslationSaveBudgetGate.NewPermits(saves: 1, replacesPolish, now), now, cancellationToken);
            if (budgetResult.IsFailure)
            {
                return Result.Failure<TranslationDetailResponse>(budgetResult.Error);
            }

            TranslationProposal? waiting = await LoadWaitingProposalAsync(translation, cancellationToken);

            Result<TranslationProposal> proposeResult = translation.Propose(
                command.TranslatedText, translatorId, TranslationProposalOrigin.Save, null, waiting, now);
            if (proposeResult.IsFailure)
            {
                return Result.Failure<TranslationDetailResponse>(proposeResult.Error);
            }

            TranslationProposalId writtenId = proposeResult.Value.Id;
            _proposalRepository.Insert(proposeResult.Value);

            // One SaveChanges: EF marks the old proposal replaced before it inserts the new one (spec 0014).
            // When a fault hides whether the commit landed, the new proposal tells: a plain retry would insert
            // it again and fail on its key.
            await _unitOfWork.SaveChangesInTransactionAsync(
                verifyCancellationToken => _readDbContext.TranslationProposals
                    .AnyAsync(proposal => proposal.Id == writtenId, verifyCancellationToken),
                cancellationToken);

            if (replacesPolish)
            {
                _saveBudgetGate.LogOverwrite(_logger, translatorId, command.FileId, command.GossipId, previousStatus);
            }

            // Through the read model, so the response carries the joined display names (ADR-0004).
            TranslationDetailRow? row = await _readDbContext.Translations
                .Where(readModel => readModel.Id == translation.Id)
                .Select(TranslationProjections.ToDetailRow)
                .FirstOrDefaultAsync(cancellationToken);

            return row is null
                ? Result.Failure<TranslationDetailResponse>(DomainErrors.TranslationEntity.NotFound(command.FileId, command.GossipId))
                : Result.Success(row.ToResponse());
        }

        private async Task<TranslationProposal?> LoadWaitingProposalAsync(
            Translation translation,
            CancellationToken cancellationToken)
        {
            if (translation.WaitingProposalId is not { } waitingId)
            {
                return null;
            }

            IReadOnlyList<TranslationProposal> proposals =
                await _proposalRepository.GetByIdsAsync([waitingId], cancellationToken);
            return proposals.SingleOrDefault();
        }
    }

    public void MapEndpoint(IEndpointRouteBuilder endpointRouteBuilder)
    {
        endpointRouteBuilder.MapPut("/api/v1/translations", async (
                UpsertTranslationRequest request,
                ICommandHandler<Command, Result<TranslationDetailResponse>> handler,
                CancellationToken cancellationToken) =>
            {
                Command command = new(request.FileId, request.GossipId, request.TranslatedText);

                Result<TranslationDetailResponse> result = await handler.Handle(command, cancellationToken);

                return result.IsSuccess
                    ? Results.Ok(result.Value)
                    : Results.Problem(result.Error.ToProblemDetails());
            })
            .WithName(nameof(UpsertTranslation))
            .WithTags("Translations")
            .RequireAuthorization(AuthorizationPolicies.RequireTranslatorRole)
            .Produces<TranslationDetailResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
    }
}
