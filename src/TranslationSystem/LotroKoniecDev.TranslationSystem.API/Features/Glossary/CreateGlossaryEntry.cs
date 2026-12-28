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
/// Adds an agreed term (spec 0024). It works at once, with no second approval. The same English and Polish
/// pair can be there only once; two meanings of one word are two entries with different Polish.
/// </summary>
internal sealed class CreateGlossaryEntry : IEndpoint
{
    internal sealed record Command(
        string EnglishTerm,
        string PolishTerm,
        string? Note,
        IReadOnlyList<string> OtherPolishForms,
        bool WarnsWhenMissing) : ICommand<Result<GlossaryEntryResponse>>;

    /// <summary>
    /// The value objects check the texts, so each problem keeps its own error code.
    /// </summary>
    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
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

            GlossaryEntryText text = textResult.Value;
            if (await _glossaryEntryRepository.ExistsPairAsync(text.EnglishTerm, text.PolishTerm, exceptId: null, cancellationToken))
            {
                return Result.Failure<GlossaryEntryResponse>(
                    DomainErrors.GlossaryEntry.AlreadyExists(text.EnglishTerm.Value, text.PolishTerm.Value));
            }

            // Commits the caller's Translator row before the foreign key is written (ADR-0004).
            Result<TranslatorId> provisionResult = await _translatorProvisioner.ProvisionCurrentAsync(cancellationToken);
            if (provisionResult.IsFailure)
            {
                return Result.Failure<GlossaryEntryResponse>(provisionResult.Error);
            }

            GlossaryEntry entry = GlossaryEntry.Create(text, provisionResult.Value, _timeProvider.GetUtcNow());
            _glossaryEntryRepository.Insert(entry);

            // When a fault hides whether the commit landed, the new history row tells: a plain retry would
            // insert it again and fail on its key.
            GlossaryChangeId newChangeId = entry.NewChanges[^1].Id;
            await _unitOfWork.SaveChangesInTransactionAsync(
                verifyCancellationToken => _readDbContext.GlossaryChanges
                    .AnyAsync(change => change.Id == newChangeId, verifyCancellationToken),
                cancellationToken);

            GlossaryEntryResponse response = await _readDbContext.GlossaryEntries
                .Where(readModel => readModel.Id == entry.Id)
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
    }

    public void MapEndpoint(IEndpointRouteBuilder endpointRouteBuilder)
    {
        endpointRouteBuilder.MapPost("/api/v1/glossary", async (
                CreateGlossaryEntryRequest request,
                ICommandHandler<Command, Result<GlossaryEntryResponse>> handler,
                CancellationToken cancellationToken) =>
            {
                Command command = new(
                    request.EnglishTerm,
                    request.PolishTerm,
                    request.Note,
                    request.OtherPolishForms ?? [],
                    request.WarnsWhenMissing);

                Result<GlossaryEntryResponse> result = await handler.Handle(command, cancellationToken);

                // No Location: an entry has no address of its own to read, only its place in the list.
                return result.IsSuccess
                    ? Results.Created((string?)null, result.Value)
                    : Results.Problem(result.Error.ToProblemDetails());
            })
            .WithName(nameof(CreateGlossaryEntry))
            .WithTags("Glossary")
            .RequireAuthorization(AuthorizationPolicies.RequireReviewerRole)
            .Produces<GlossaryEntryResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }
}
