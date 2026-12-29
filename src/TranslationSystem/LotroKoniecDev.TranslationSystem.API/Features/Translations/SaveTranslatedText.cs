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
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.Abstractions;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;

namespace LotroKoniecDev.TranslationSystem.API.Features.Translations;

/// <summary>
/// Saves the translator's Polish for one row, at the row's own text address (#1588), as a waiting proposal
/// (spec 0014). A save never changes what players get, so it schedules no rebuild. Polish with a different
/// number of placeholders than the English is refused (#1437), and so is a save whose <c>If-Match</c> does
/// not name the text the row shows; the text it already shows changes nothing (#1589). A plain translator
/// (neither Admin nor Reviewer) spends the per-account save budget of ADR-0072 first.
/// </summary>
internal sealed partial class SaveTranslatedText : IEndpoint
{
    internal sealed record Command(
        TranslationId Id,
        string TranslatedText,
        IReadOnlyList<EntityTagHeaderValue> SeenTags)
        : ICommand<Result<TranslationDetailResponse>>;

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(command => command.Id)
                .NotEqual(TranslationId.Empty)
                .WithMessage("The translation id is required.");

            RuleFor(command => command.TranslatedText)
                .MustBeAWritableTranslation();
        }
    }

    internal sealed partial class Handler : ICommandHandler<Command, Result<TranslationDetailResponse>>
    {
        private readonly IValidator<Command> _validator;
        private readonly ITranslationRepository _translationRepository;
        private readonly IUnitOfWork _unitOfWork;
        private readonly ITranslatorProvisioner _translatorProvisioner;
        private readonly IApplicationReadDbContext _readDbContext;
        private readonly TimeProvider _timeProvider;
        private readonly TranslationSaveBudgetGate _saveBudgetGate;
        private readonly IPublicProgressRefreshScheduler _progressScheduler;
        private readonly ILogger<Handler> _logger;

        public async ValueTask<Result<TranslationDetailResponse>> Handle(Command command, CancellationToken cancellationToken)
        {
            // Before every check: without these characters the text can be blank or hold one placeholder more.
            command = command with { TranslatedText = UnsupportedCharacters.RemoveFrom(command.TranslatedText) };

            ValidationResult validationResult = await _validator.ValidateAsync(command, cancellationToken);
            if (!validationResult.IsValid)
            {
                string message = string.Join("; ", validationResult.Errors.Select(failure => failure.ErrorMessage));
                return Result.Failure<TranslationDetailResponse>(new Error("Translations.Validation", message, TypeOfError.Validation));
            }

            Maybe<Translation> translationMaybe = await _translationRepository.GetByIdAsync(command.Id, cancellationToken);
            if (translationMaybe.HasNoValue)
            {
                return Result.Failure<TranslationDetailResponse>(DomainErrors.TranslationEntity.NotFound(command.Id));
            }

            Translation translation = translationMaybe.Value;

            // Before the save permit, which commits on its own, so a refused save spends nothing (ADR-0072 §4).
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

            Result shownTextResult = TranslationSaveBudgetGate.CheckShownText(
                _logger, translatorId, translation, command.TranslatedText, command.SeenTags);
            if (shownTextResult.IsFailure)
            {
                return Result.Failure<TranslationDetailResponse>(shownTextResult.Error);
            }

            // A retry after a lost answer, a double click, or two people who typed the same text. The first
            // attempt may have committed and failed before its signal, so this one sends it too.
            if (translation.Shows(command.TranslatedText))
            {
                _progressScheduler.ScheduleRefresh();
                return await ReadDetailAsync(translation.Id, cancellationToken);
            }

            TranslationStatus previousStatus = translation.Status;

            // A row with Polish, live or waiting, keeps the overwrite budget's effect (ADR-0072, spec 0014).
            bool replacesPolish = translation.TranslatedText is not null;
            DateTimeOffset now = _timeProvider.GetUtcNow();

            Result budgetResult = await _saveBudgetGate.SpendAsync(
                _logger, translatorId, TranslationSaveBudgetGate.NewPermits(saves: 1, overwrites: replacesPolish ? 1 : 0, now), now, cancellationToken);
            if (budgetResult.IsFailure)
            {
                return Result.Failure<TranslationDetailResponse>(budgetResult.Error);
            }

            Result<TranslationProposal> proposeResult = translation.Propose(
                command.TranslatedText, translatorId, TranslationProposalOrigin.Save, null, now);
            if (proposeResult.IsFailure)
            {
                return Result.Failure<TranslationDetailResponse>(proposeResult.Error);
            }

            TranslationProposalId writtenId = proposeResult.Value.Id;

            // One SaveChanges: EF marks the old proposal replaced before it inserts the new one (spec 0014).
            // When a fault hides whether the commit landed, the new proposal tells: a plain retry would insert
            // it again and fail on its key.
            await _unitOfWork.SaveChangesInTransactionAsync(
                verifyCancellationToken => _readDbContext.TranslationProposals
                    .AnyAsync(proposal => proposal.Id == writtenId, verifyCancellationToken),
                cancellationToken);
            _progressScheduler.ScheduleRefresh();

            if (replacesPolish)
            {
                _saveBudgetGate.LogOverwrite(
                    _logger, translatorId, translation.FragmentKey.FileId, translation.FragmentKey.GossipId, previousStatus);
            }

            LogTranslationSaved(
                _logger, translatorId.Value, translation.FragmentKey.FileId, translation.FragmentKey.GossipId);

            return await ReadDetailAsync(translation.Id, cancellationToken);
        }

        public Handler(
            IValidator<Command> validator,
            ITranslationRepository translationRepository,
            IUnitOfWork unitOfWork,
            ITranslatorProvisioner translatorProvisioner,
            IApplicationReadDbContext readDbContext,
            TimeProvider timeProvider,
            TranslationSaveBudgetGate saveBudgetGate,
            IPublicProgressRefreshScheduler progressScheduler,
            ILogger<Handler> logger)
        {
            _validator = validator;
            _translationRepository = translationRepository;
            _unitOfWork = unitOfWork;
            _translatorProvisioner = translatorProvisioner;
            _readDbContext = readDbContext;
            _timeProvider = timeProvider;
            _saveBudgetGate = saveBudgetGate;
            _progressScheduler = progressScheduler;
            _logger = logger;
        }

        /// <summary>Through the read model, so the response carries the joined display names (ADR-0004).</summary>
        private async Task<Result<TranslationDetailResponse>> ReadDetailAsync(
            TranslationId id,
            CancellationToken cancellationToken)
        {
            TranslationDetailRow? row = await TranslationDetailReader.ReadAsync(_readDbContext, id, cancellationToken);

            return row is null
                ? Result.Failure<TranslationDetailResponse>(DomainErrors.TranslationEntity.NotFound(id))
                : Result.Success(row.ToResponse());
        }

        [LoggerMessage(EventId = EventIds.TranslationSaved, Level = LogLevel.Information,
            Message = TranslationSaveBudgetLogText.SavedTemplate)]
        private static partial void LogTranslationSaved(ILogger logger, Guid translatorId, int fileId, long gossipId);
    }

    public void MapEndpoint(IEndpointRouteBuilder endpointRouteBuilder)
    {
        endpointRouteBuilder.MapPut("/api/v1/translations/{id:guid}/translated-text", async (
                Guid id,
                SaveTranslatedTextRequest request,
                [FromHeader(Name = TranslatedTextETag.RequestHeader)] string? ifMatch,
                ICommandHandler<Command, Result<TranslationDetailResponse>> handler,
                CancellationToken cancellationToken) =>
            {
                Command command = new(
                    TranslationId.FromValue(id), request.TranslatedText, TranslatedTextETag.SentIn(ifMatch));

                Result<TranslationDetailResponse> result = await handler.Handle(command, cancellationToken);

                return result.IsSuccess
                    ? Results.Ok(result.Value)
                    : Results.Problem(result.Error.ToProblemDetails());
            })
            .WithName(nameof(SaveTranslatedText))
            .WithTags("Translations")
            .RequireAuthorization(AuthorizationPolicies.RequireTranslatorRole)
            .Produces<TranslationDetailResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
    }
}
