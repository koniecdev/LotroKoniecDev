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
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationProposalAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationProposalAggregate.Repositories;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.Abstractions;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationProposalAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.API.Features.Translations;

/// <summary>
/// The many-row <see cref="ApproveTranslation"/> (#322, spec 0014). Each item names the proposal the list
/// showed and the row's <c>UpdatedAt</c>. The selection is a snapshot, so a row that can no longer be
/// approved that way is skipped: one out-of-date row never fails the batch, and there is no 404, 409 or 422
/// for a single row. A repeat that already took effect is skipped too, so a retry reports the real state.
/// </summary>
internal sealed class BulkApproveTranslations : IEndpoint
{
    /// <summary>
    /// The translations list's largest page size: a checkbox selection never covers more than one page.
    /// </summary>
    internal const int MaxItems = 100;

    internal sealed record Item(TranslationId Id, TranslationProposalId ProposalId, DateTimeOffset UpdatedAt);

    internal sealed record Command(IReadOnlyList<Item> Items)
        : ICommand<Result<BulkApproveTranslationsResponse>>;

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(command => command.Items)
                .NotEmpty()
                .WithMessage("At least one translation is required.");

            RuleFor(command => command.Items)
                .Must(items => items.Count <= MaxItems)
                .WithMessage($"A bulk approve carries at most {MaxItems} translations.");

            RuleForEach(command => command.Items)
                .Must(item => item.Id != TranslationId.Empty
                              && item.ProposalId != TranslationProposalId.Empty
                              && item.UpdatedAt != default)
                .WithMessage("Each item needs the translation id, the proposal id and the last change time.");
        }
    }

    internal sealed class Handler : ICommandHandler<Command, Result<BulkApproveTranslationsResponse>>
    {
        private readonly IValidator<Command> _validator;
        private readonly ITranslationRepository _translationRepository;
        private readonly ITranslationProposalRepository _proposalRepository;
        private readonly IUnitOfWork _unitOfWork;
        private readonly ITranslatorProvisioner _translatorProvisioner;
        private readonly IApplicationReadDbContext _readDbContext;
        private readonly TimeProvider _timeProvider;
        private readonly ITranslationFileRebuildScheduler _rebuildScheduler;

        public Handler(
            IValidator<Command> validator,
            ITranslationRepository translationRepository,
            ITranslationProposalRepository proposalRepository,
            IUnitOfWork unitOfWork,
            ITranslatorProvisioner translatorProvisioner,
            IApplicationReadDbContext readDbContext,
            TimeProvider timeProvider,
            ITranslationFileRebuildScheduler rebuildScheduler)
        {
            _validator = validator;
            _translationRepository = translationRepository;
            _proposalRepository = proposalRepository;
            _unitOfWork = unitOfWork;
            _translatorProvisioner = translatorProvisioner;
            _readDbContext = readDbContext;
            _timeProvider = timeProvider;
            _rebuildScheduler = rebuildScheduler;
        }

        public async ValueTask<Result<BulkApproveTranslationsResponse>> Handle(Command command, CancellationToken cancellationToken)
        {
            ValidationResult validationResult = await _validator.ValidateAsync(command, cancellationToken);
            if (!validationResult.IsValid)
            {
                string message = string.Join("; ", validationResult.Errors.Select(failure => failure.ErrorMessage));
                return Result.Failure<BulkApproveTranslationsResponse>(new Error("Translations.Validation", message, TypeOfError.Validation));
            }

            // Only the first item for a row counts, so Approved + Skipped == Requested holds (INV-8.12).
            List<Item> items = command.Items
                .GroupBy(item => item.Id)
                .Select(group => group.First())
                .ToList();

            // If this fails nothing can be credited, so the whole batch fails, as the single approve does.
            Result<TranslatorId> provisionResult = await _translatorProvisioner.ProvisionCurrentAsync(cancellationToken);
            if (provisionResult.IsFailure)
            {
                return Result.Failure<BulkApproveTranslationsResponse>(provisionResult.Error);
            }

            IReadOnlyList<Translation> rows = await _translationRepository.GetByIdsAsync(
                items.Select(item => item.Id).ToList(), cancellationToken);
            Dictionary<TranslationId, Translation> rowsById = rows.ToDictionary(row => row.Id);

            List<TranslationProposalId> proposalIds = items.Select(item => item.ProposalId)
                .Concat(rows.Where(row => row.LiveProposalId is not null).Select(row => row.LiveProposalId!.Value))
                .Distinct()
                .ToList();
            Dictionary<TranslationProposalId, TranslationProposal> proposalsById =
                (await _proposalRepository.GetByIdsAsync(proposalIds, cancellationToken))
                .ToDictionary(proposal => proposal.Id);

            DateTimeOffset now = _timeProvider.GetUtcNow();
            int approved = 0;
            bool anyRepeat = false;
            TranslationId? firstApprovedId = null;
            TranslationProposalId? firstLiveId = null;
            foreach (Item item in items)
            {
                if (!rowsById.TryGetValue(item.Id, out Translation? row))
                {
                    continue;
                }

                TranslationProposal? named = proposalsById.GetValueOrDefault(item.ProposalId);
                TranslationProposal? live = row.LiveProposalId is { } liveId ? proposalsById.GetValueOrDefault(liveId) : null;

                // The domain refuses a stale proposal, a changed row, a frozen row and a removed one; a repeat
                // succeeds but changed nothing, so it is skipped as well.
                Result<TranslationApproval> approveResult = row.Approve(named, live, item.UpdatedAt, provisionResult.Value, now);
                if (approveResult.IsFailure)
                {
                    continue;
                }

                if (approveResult.Value.TookEffectBefore)
                {
                    anyRepeat = true;
                    continue;
                }

                if (approveResult.Value.AddedCopy is { } copy)
                {
                    _proposalRepository.Insert(copy);
                }

                firstApprovedId ??= row.Id;
                firstLiveId ??= approveResult.Value.AddedCopy?.Id ?? item.ProposalId;
                approved++;
            }

            if (approved > 0)
            {
                // One transaction, so one approved row's live pointer tells whether a commit hidden by a fault
                // landed: a plain retry would insert the copies again and fail on their keys.
                TranslationId verifyRowId = firstApprovedId!.Value;
                TranslationProposalId verifyLiveId = firstLiveId!.Value;
                await _unitOfWork.SaveChangesInTransactionAsync(
                    verifyCancellationToken => _readDbContext.Translations
                        .AnyAsync(row => row.Id == verifyRowId && row.LiveProposalId == verifyLiveId, verifyCancellationToken),
                    cancellationToken);
            }

            // Scheduled, not awaited (PERF-04, ADR-0021 §1). A repeat saves nothing, but the first attempt's
            // process may have stopped before its rebuild ran.
            if (approved > 0 || anyRepeat)
            {
                _rebuildScheduler.Schedule(SupportedLanguages.Polish);
            }

            int requested = items.Count;
            return Result.Success(new BulkApproveTranslationsResponse(requested, approved, requested - approved));
        }
    }

    public void MapEndpoint(IEndpointRouteBuilder endpointRouteBuilder)
    {
        endpointRouteBuilder.MapPost("/api/v1/translations/approve", async (
                BulkApproveTranslationsRequest request,
                ICommandHandler<Command, Result<BulkApproveTranslationsResponse>> handler,
                CancellationToken cancellationToken) =>
            {
                // A missing body leaves Items null, and a null item becomes an empty one; validation then
                // answers 400, never a 500.
                IReadOnlyList<BulkApproveTranslationItem?> items = request.Items ?? [];
                Command command = new([
                    .. items.Select(item => item is null
                        ? new Item(TranslationId.Empty, TranslationProposalId.Empty, default)
                        : new Item(
                            TranslationId.FromValue(item.Id),
                            TranslationProposalId.FromValue(item.ProposalId),
                            item.UpdatedAt))
                ]);

                Result<BulkApproveTranslationsResponse> result = await handler.Handle(command, cancellationToken);

                return result.IsSuccess
                    ? Results.Ok(result.Value)
                    : Results.Problem(result.Error.ToProblemDetails());
            })
            .WithName(nameof(BulkApproveTranslations))
            .WithTags("Translations")
            .RequireAuthorization(AuthorizationPolicies.RequireAdminRole)
            .Produces<BulkApproveTranslationsResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden);
    }
}
