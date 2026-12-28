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
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.Repositories;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.Abstractions;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.API.Features.Glossary;

/// <summary>
/// Takes a term out of the glossary (spec 0024). The row stays for the history, and removing it again is a
/// success that writes nothing.
/// </summary>
internal sealed class RemoveGlossaryEntry : IEndpoint
{
    internal sealed record Command(GlossaryEntryId Id) : ICommand<Result>;

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(command => command.Id)
                .NotEqual(GlossaryEntryId.Empty)
                .WithMessage("The glossary entry id is required.");
        }
    }

    internal sealed class Handler : ICommandHandler<Command, Result>
    {
        private readonly IValidator<Command> _validator;
        private readonly IGlossaryEntryRepository _glossaryEntryRepository;
        private readonly IUnitOfWork _unitOfWork;
        private readonly ITranslatorProvisioner _translatorProvisioner;
        private readonly IApplicationReadDbContext _readDbContext;
        private readonly TimeProvider _timeProvider;

        public async ValueTask<Result> Handle(Command command, CancellationToken cancellationToken)
        {
            ValidationResult validationResult = await _validator.ValidateAsync(command, cancellationToken);
            if (!validationResult.IsValid)
            {
                string message = string.Join("; ", validationResult.Errors.Select(failure => failure.ErrorMessage));
                return Result.Failure(new Error("Glossary.Validation", message, TypeOfError.Validation));
            }

            // Commits the caller's Translator row before the foreign key is written (ADR-0004).
            Result<TranslatorId> provisionResult = await _translatorProvisioner.ProvisionCurrentAsync(cancellationToken);
            if (provisionResult.IsFailure)
            {
                return Result.Failure(provisionResult.Error);
            }

            try
            {
                return await RemoveAsync(command.Id, provisionResult.Value, cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Another write landed after the load, maybe the first click of a double click. The fresh entry
                // knows whether there is still something to remove.
                _unitOfWork.ClearChangeTracker();
                return await RemoveAsync(command.Id, provisionResult.Value, cancellationToken);
            }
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

        private async Task<Result> RemoveAsync(
            GlossaryEntryId id, TranslatorId removedBy, CancellationToken cancellationToken)
        {
            Maybe<GlossaryEntry> entryMaybe = await _glossaryEntryRepository.GetByIdAsync(id, cancellationToken);
            if (entryMaybe.HasNoValue)
            {
                return Result.Failure(DomainErrors.GlossaryEntry.NotFound(id));
            }

            GlossaryEntry entry = entryMaybe.Value;
            entry.Remove(removedBy, _timeProvider.GetUtcNow());
            if (entry.NewChanges is not [.., { } newChange])
            {
                return Result.Success();
            }

            // When a fault hides whether the commit landed, the new history row tells: a plain retry would
            // insert it again and fail on its key.
            await _unitOfWork.SaveChangesInTransactionAsync(
                verifyCancellationToken => _readDbContext.GlossaryChanges
                    .AnyAsync(change => change.Id == newChange.Id, verifyCancellationToken),
                cancellationToken);

            return Result.Success();
        }
    }

    public void MapEndpoint(IEndpointRouteBuilder endpointRouteBuilder)
    {
        endpointRouteBuilder.MapDelete("/api/v1/glossary/{id:guid}", async (
                Guid id,
                ICommandHandler<Command, Result> handler,
                CancellationToken cancellationToken) =>
            {
                Result result = await handler.Handle(new Command(GlossaryEntryId.FromValue(id)), cancellationToken);

                return result.IsSuccess
                    ? Results.NoContent()
                    : Results.Problem(result.Error.ToProblemDetails());
            })
            .WithName(nameof(RemoveGlossaryEntry))
            .WithTags("Glossary")
            .RequireAuthorization(AuthorizationPolicies.RequireReviewerRole)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }
}
