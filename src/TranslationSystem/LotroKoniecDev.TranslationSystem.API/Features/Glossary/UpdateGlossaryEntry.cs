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
using LotroKoniecDev.TranslationSystem.Contracts.Glossary;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.Repositories;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.Abstractions;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.API.Features.Glossary;

/// <summary>
/// Changes an agreed term (spec 0024). The caller names the version it saw, so two people who edit the same
/// entry never overwrite each other. The same text again is a success that writes nothing.
/// </summary>
internal sealed class UpdateGlossaryEntry : IEndpoint
{
    internal sealed record Command(
        GlossaryEntryId Id,
        string EnglishTerm,
        string PolishTerm,
        string? Note,
        IReadOnlyList<string> OtherPolishForms,
        bool WarnsWhenMissing,
        int SeenVersion) : ICommand<Result<GlossaryEntryResponse>>;

    /// <summary>
    /// The value objects check the texts, so each problem keeps its own error code.
    /// </summary>
    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(command => command.Id)
                .NotEqual(GlossaryEntryId.Empty)
                .WithMessage("The glossary entry id is required.");

            RuleFor(command => command.SeenVersion)
                .GreaterThan(0)
                .WithMessage("The version of the glossary entry is required.");

            // One problem for the whole list, never one for each element: a request can hold millions.
            RuleFor(command => command.OtherPolishForms)
                .Must(forms => forms.All(form => form is not null))
                .WithMessage("A Polish form cannot be null.");
        }
    }

    internal sealed class Handler : ICommandHandler<Command, Result<GlossaryEntryResponse>>
    {
        private readonly IValidator<Command> _validator;
        private readonly IGlossaryEntryRepository _glossaryEntryRepository;
        private readonly IUnitOfWork _unitOfWork;
        private readonly ITranslatorProvisioner _translatorProvisioner;
        private readonly IApplicationReadDbContext _readDbContext;
        private readonly TimeProvider _timeProvider;

        public async ValueTask<Result<GlossaryEntryResponse>> Handle(Command command, CancellationToken cancellationToken)
        {
            ValidationResult validationResult = await _validator.ValidateAsync(command, cancellationToken);
            if (!validationResult.IsValid)
            {
                string message = string.Join("; ", validationResult.Errors.Select(failure => failure.ErrorMessage));
                return Result.Failure<GlossaryEntryResponse>(new Error("Glossary.Validation", message, TypeOfError.Validation));
            }

            Result<GlossaryEntryText> textResult = GlossaryEntryText.Create(
                command.EnglishTerm, command.PolishTerm, command.Note, command.OtherPolishForms, command.WarnsWhenMissing);
            if (textResult.IsFailure)
            {
                return Result.Failure<GlossaryEntryResponse>(textResult.Error);
            }

            // Commits the caller's Translator row before the foreign key is written (ADR-0004).
            Result<TranslatorId> provisionResult = await _translatorProvisioner.ProvisionCurrentAsync(cancellationToken);
            if (provisionResult.IsFailure)
            {
                return Result.Failure<GlossaryEntryResponse>(provisionResult.Error);
            }

            Result changeResult;
            try
            {
                changeResult = await ChangeAsync(command, textResult.Value, provisionResult.Value, cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Another write landed after the load, maybe the first click of a double click. The fresh entry
                // knows the right answer: a success for the same text, a conflict for another one.
                _unitOfWork.ClearChangeTracker();
                changeResult = await ChangeAsync(command, textResult.Value, provisionResult.Value, cancellationToken);
            }

            if (changeResult.IsFailure)
            {
                return Result.Failure<GlossaryEntryResponse>(changeResult.Error);
            }

            GlossaryEntryResponse response = await _readDbContext.GlossaryEntries
                .Where(readModel => readModel.Id == command.Id)
                .Select(GlossaryProjections.ToEntryResponse)
                .FirstAsync(cancellationToken);

            return Result.Success(response);
        }

        public Handler(
            IValidator<Command> validator,
            IGlossaryEntryRepository glossaryEntryRepository,
            IUnitOfWork unitOfWork,
            ITranslatorProvisioner translatorProvisioner,
            IApplicationReadDbContext readDbContext,
            TimeProvider timeProvider)
        {
            _validator = validator;
            _glossaryEntryRepository = glossaryEntryRepository;
            _unitOfWork = unitOfWork;
            _translatorProvisioner = translatorProvisioner;
            _readDbContext = readDbContext;
            _timeProvider = timeProvider;
        }

        private async Task<Result> ChangeAsync(
            Command command, GlossaryEntryText text, TranslatorId changedBy, CancellationToken cancellationToken)
        {
            Maybe<GlossaryEntry> entryMaybe = await _glossaryEntryRepository.GetByIdAsync(command.Id, cancellationToken);
            if (entryMaybe.HasNoValue)
            {
                return Result.Failure(DomainErrors.GlossaryEntry.NotFound(command.Id));
            }

            GlossaryEntry entry = entryMaybe.Value;
            Result changeResult = entry.Change(text, changedBy, command.SeenVersion, _timeProvider.GetUtcNow());
            if (changeResult.IsFailure)
            {
                return changeResult;
            }

            if (await _glossaryEntryRepository.ExistsPairAsync(text.EnglishTerm, text.PolishTerm, entry.Id, cancellationToken))
            {
                return Result.Failure(DomainErrors.GlossaryEntry.AlreadyExists(text.EnglishTerm.Value, text.PolishTerm.Value));
            }

            if (entry.NewChanges is [.., { } newChange])
            {
                // When a fault hides whether the commit landed, the new history row tells: a plain retry would
                // insert it again and fail on its key.
                await _unitOfWork.SaveChangesInTransactionAsync(
                    verifyCancellationToken => _readDbContext.GlossaryChanges
                        .AnyAsync(change => change.Id == newChange.Id, verifyCancellationToken),
                    cancellationToken);
            }

            return Result.Success();
        }
    }

    public void MapEndpoint(IEndpointRouteBuilder endpointRouteBuilder)
    {
        endpointRouteBuilder.MapPut("/api/v1/glossary/{id:guid}", async (
                Guid id,
                UpdateGlossaryEntryRequest request,
                ICommandHandler<Command, Result<GlossaryEntryResponse>> handler,
                CancellationToken cancellationToken) =>
            {
                Command command = new(
                    GlossaryEntryId.FromValue(id),
                    request.EnglishTerm,
                    request.PolishTerm,
                    request.Note,
                    request.OtherPolishForms ?? [],
                    request.WarnsWhenMissing,
                    request.Version);

                Result<GlossaryEntryResponse> result = await handler.Handle(command, cancellationToken);

                return result.IsSuccess
                    ? Results.Ok(result.Value)
                    : Results.Problem(result.Error.ToProblemDetails());
            })
            .WithName(nameof(UpdateGlossaryEntry))
            .WithTags("Glossary")
            .RequireAuthorization(AuthorizationPolicies.RequireReviewerRole)
            .Produces<GlossaryEntryResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }
}
