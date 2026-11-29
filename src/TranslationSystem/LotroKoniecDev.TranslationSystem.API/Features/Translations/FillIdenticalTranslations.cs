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
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationProposalAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationProposalAggregate.Repositories;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.Abstractions;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.Persistence.SaveBudget;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationProposalAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationProposalAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.API.Features.Translations;

/// <summary>
/// Saves the typed Polish in this row and in every live row with no Polish whose English and args are the
/// same, in one action (#1587, spec 0019). Every write is a waiting proposal, so nothing changes the game
/// file (spec 0014). A row with Polish is never touched. This row gets a proposal only when the text differs
/// from the one the form shows (the waiting proposal, else the live text); each copy links to the proposal
/// it copies. Its own endpoint, not an option on the save, because it changes more rows than its address
/// names (ADR-0040 amendment).
/// </summary>
internal sealed partial class FillIdenticalTranslations : IEndpoint
{
    internal sealed record Command(TranslationId Id, string TranslatedText)
        : ICommand<Result<FillIdenticalTranslationsResponse>>;

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(command => command.Id)
                .NotEqual(TranslationId.Empty)
                .WithMessage("The translation id is required.");

            // Every copy has the same English, so one check of the typed text covers all of them.
            RuleFor(command => command.TranslatedText)
                .MustBeAWritableTranslation();
        }
    }

    internal sealed partial class Handler : ICommandHandler<Command, Result<FillIdenticalTranslationsResponse>>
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

        public async ValueTask<Result<FillIdenticalTranslationsResponse>> Handle(
            Command command,
            CancellationToken cancellationToken)
        {
            ValidationResult validationResult = await _validator.ValidateAsync(command, cancellationToken);
            if (!validationResult.IsValid)
            {
                string message = string.Join("; ", validationResult.Errors.Select(failure => failure.ErrorMessage));
                return Result.Failure<FillIdenticalTranslationsResponse>(
                    new Error("Translations.Validation", message, TypeOfError.Validation));
            }

            Maybe<Translation> translationMaybe = await _translationRepository.GetByIdAsync(command.Id, cancellationToken);
            if (translationMaybe.HasNoValue)
            {
                return Result.Failure<FillIdenticalTranslationsResponse>(DomainErrors.TranslationEntity.NotFound(command.Id));
            }

            Translation translation = translationMaybe.Value;

            // Before any permit, so a refused fill spends nothing (ADR-0072 §4); a row out of step included.
            Result writableResult = TranslationSaveBudgetGate.CheckWritable(translation, command.TranslatedText);
            if (writableResult.IsFailure)
            {
                return Result.Failure<FillIdenticalTranslationsResponse>(writableResult.Error);
            }

            Result<TranslatorId> provisionResult = await _translatorProvisioner.ProvisionCurrentAsync(cancellationToken);
            if (provisionResult.IsFailure)
            {
                return Result.Failure<FillIdenticalTranslationsResponse>(provisionResult.Error);
            }

            TranslatorId translatorId = provisionResult.Value;
            TranslationStatus previousStatus = translation.Status;
            DateTimeOffset now = _timeProvider.GetUtcNow();
            TranslationProposal? waiting = await LoadWaitingProposalAsync(translation, cancellationToken);

            // The text as the save stores it (#1476), made once and shared by every row. It is compared with the
            // text the form shows, so an untouched field adds no proposal and spends no overwrite.
            string storedText = translation.Source.RemoveTrailingLineBreaksFrom(command.TranslatedText);
            string? shownText = waiting?.Text.Value ?? translation.TranslatedText;
            bool changed = !string.Equals(shownText, storedText, StringComparison.Ordinal);
            bool replacesPolish = changed && translation.TranslatedText is not null;

            // A copy that cannot fit is refused on two counts, before the rows to fill are loaded (ADR-0072
            // amendment). Rows can change in between, so everything after the load uses the loaded rows.
            int emptyRowCount = await _translationRepository.CountEmptyRowsWithSourceAsync(
                translation.Source, translation.Id, cancellationToken);
            int saves = emptyRowCount + (changed ? 1 : 0);
            if (saves > 0)
            {
                Result roomResult = await _saveBudgetGate.CheckRoomAsync(
                    _logger, translatorId, saves, replacesPolish, now, cancellationToken);
                if (roomResult.IsFailure)
                {
                    return Result.Failure<FillIdenticalTranslationsResponse>(roomResult.Error);
                }
            }

            // Found again now, never sent by the client, so a row filled after the page load is left alone.
            IReadOnlyList<Translation> emptyRows = saves > 0
                ? await _translationRepository.GetEmptyRowsWithSourceAsync(translation.Source, translation.Id, cancellationToken)
                : [];

            if (changed || emptyRows.Count > 0)
            {
                Result saveResult = await SaveAsync(
                    translation, waiting, emptyRows, command.TranslatedText, changed, replacesPolish, translatorId, now);
                if (saveResult.IsFailure)
                {
                    return Result.Failure<FillIdenticalTranslationsResponse>(saveResult.Error);
                }

                if (replacesPolish)
                {
                    _saveBudgetGate.LogOverwrite(
                        _logger, translatorId, translation.FragmentKey.FileId, translation.FragmentKey.GossipId, previousStatus);
                }

                LogIdenticalRowsFilled(
                    _logger, translatorId.Value, translation.FragmentKey.FileId, translation.FragmentKey.GossipId,
                    emptyRows.Count, changed);
            }

            // Through the read model, so the response carries the joined display names (ADR-0004).
            TranslationDetailRow? detail = await _readDbContext.Translations
                .Where(row => row.Id == translation.Id)
                .Select(TranslationProjections.ToDetailRow)
                .FirstOrDefaultAsync(cancellationToken);

            return detail is null
                ? Result.Failure<FillIdenticalTranslationsResponse>(DomainErrors.TranslationEntity.NotFound(command.Id))
                : Result.Success(new FillIdenticalTranslationsResponse(detail.ToResponse(), emptyRows.Count, changed));
        }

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

        /// <summary>
        /// The permits, this row and every copy are one action (ADR-0072 amendment of 2026-11-27). From the
        /// permits to the end nothing listens to the request's token, so a client that leaves never stops a
        /// fill halfway, and any failure on the way hands every permit back.
        /// </summary>
        private async Task<Result> SaveAsync(
            Translation translation,
            TranslationProposal? waiting,
            IReadOnlyList<Translation> emptyRows,
            string typedText,
            bool changed,
            bool replacesPolish,
            TranslatorId translatorId,
            DateTimeOffset now)
        {
            IReadOnlyList<TranslationSavePermit> permits =
                TranslationSaveBudgetGate.NewPermits(emptyRows.Count + (changed ? 1 : 0), replacesPolish, now);

            // From the first permit on, so a failure inside the permit step itself gives them back too.
            try
            {
                Result budgetResult = await _saveBudgetGate.SpendAsync(
                    _logger, translatorId, permits, now, CancellationToken.None);
                if (budgetResult.IsFailure)
                {
                    return budgetResult;
                }

                TranslationProposalId? copiedFrom = translation.WaitingProposalId ?? translation.LiveProposalId;
                TranslationProposalId? firstWrittenId = null;

                if (changed)
                {
                    Result<TranslationProposal> proposeResult = translation.Propose(
                        typedText, translatorId, TranslationProposalOrigin.Save, null, waiting, now);
                    if (proposeResult.IsFailure)
                    {
                        await _saveBudgetGate.HandBackAsync(_logger, translatorId, permits);
                        return proposeResult;
                    }

                    _proposalRepository.Insert(proposeResult.Value);
                    copiedFrom = proposeResult.Value.Id;
                    firstWrittenId = proposeResult.Value.Id;
                }

                // An unchanged field shows text that is already a proposal, because a row in step with Polish
                // always has one (spec 0014).
                TranslationProposalId copiedFromId = copiedFrom
                    ?? throw new InvalidOperationException($"Translation {translation.Id} has Polish but no proposal.");

                foreach (Translation emptyRow in emptyRows)
                {
                    TranslationProposal copy = emptyRow.Propose(
                        typedText, translatorId, TranslationProposalOrigin.IdenticalTextCopy, copiedFromId, null, now).Value;
                    _proposalRepository.Insert(copy);
                    firstWrittenId ??= copy.Id;
                }

                // When a fault hides whether the commit landed, the first new proposal tells.
                TranslationProposalId writtenId = firstWrittenId!.Value;
                await _unitOfWork.SaveChangesInTransactionAsync(
                    verifyCancellationToken => _readDbContext.TranslationProposals
                        .AnyAsync(proposal => proposal.Id == writtenId, verifyCancellationToken),
                    CancellationToken.None);
            }
            catch
            {
                await _saveBudgetGate.HandBackAsync(_logger, translatorId, permits);
                throw;
            }

            return Result.Success();
        }

        [LoggerMessage(EventId = EventIds.IdenticalRowsFilled, Level = LogLevel.Information,
            Message = TranslationSaveBudgetLogText.FilledTemplate)]
        private static partial void LogIdenticalRowsFilled(
            ILogger logger, Guid translatorId, int fileId, long gossipId, int filledCount, bool translationSaved);
    }

    public void MapEndpoint(IEndpointRouteBuilder endpointRouteBuilder)
    {
        endpointRouteBuilder.MapPost("/api/v1/translations/{id:guid}/fill-identical", async (
                Guid id,
                FillIdenticalTranslationsRequest request,
                ICommandHandler<Command, Result<FillIdenticalTranslationsResponse>> handler,
                CancellationToken cancellationToken) =>
            {
                Command command = new(TranslationId.FromValue(id), request.TranslatedText);

                Result<FillIdenticalTranslationsResponse> result = await handler.Handle(command, cancellationToken);

                return result.IsSuccess
                    ? Results.Ok(result.Value)
                    : Results.Problem(result.Error.ToProblemDetails());
            })
            .WithName(nameof(FillIdenticalTranslations))
            .WithTags("Translations")
            .RequireAuthorization(AuthorizationPolicies.RequireTranslatorRole)
            .Produces<FillIdenticalTranslationsResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
    }
}
