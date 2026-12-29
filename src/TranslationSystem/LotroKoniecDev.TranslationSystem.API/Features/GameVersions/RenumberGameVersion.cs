using FluentValidation;
using FluentValidation.Results;
using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Enums;
using LotroKoniecDev.SharedKernel.Messaging;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.API.Auth;
using LotroKoniecDev.TranslationSystem.API.Common;
using LotroKoniecDev.TranslationSystem.API.Extensions;
using LotroKoniecDev.TranslationSystem.API.Features.TranslationFiles;
using LotroKoniecDev.TranslationSystem.Contracts.GameVersions;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.Repositories;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.Abstractions;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;

namespace LotroKoniecDev.TranslationSystem.API.Features.GameVersions;

/// <summary>
/// Corrects a version number that was typed wrong, also after an import (ADR-0089). The rules live in
/// <see cref="GameVersion.Renumber"/>. No other row is rewritten: every other table points at the version
/// by its id. The home page shows the number, so its held numbers are counted again (#1954).
/// </summary>
internal sealed class RenumberGameVersion : IEndpoint
{
    internal sealed record Command(GameVersionId Id, string Version) : ICommand<Result<GameVersionResponse>>;

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(command => command.Id)
                .NotEqual(GameVersionId.Empty)
                .WithMessage("The game version id is required.");

            RuleFor(command => command.Version)
                .NotEmpty()
                .MaximumLength(LotroNotationVersion.VersionMaxLength);
        }
    }

    internal sealed class Handler : ICommandHandler<Command, Result<GameVersionResponse>>
    {
        private readonly IValidator<Command> _validator;
        private readonly IGameVersionRepository _gameVersionRepository;
        private readonly IUnitOfWork _unitOfWork;
        private readonly ITranslationFileRebuildScheduler _rebuildScheduler;

        public async ValueTask<Result<GameVersionResponse>> Handle(Command command, CancellationToken cancellationToken)
        {
            ValidationResult validationResult = await _validator.ValidateAsync(command, cancellationToken);
            if (!validationResult.IsValid)
            {
                string message = string.Join("; ", validationResult.Errors.Select(failure => failure.ErrorMessage));
                return Result.Failure<GameVersionResponse>(new Error("GameVersions.Validation", message, TypeOfError.Validation));
            }

            Result<LotroNotationVersion> versionResult = LotroNotationVersion.Create(command.Version);
            if (versionResult.IsFailure)
            {
                return Result.Failure<GameVersionResponse>(versionResult.Error);
            }

            Maybe<GameVersion> gameVersionMaybe = await _gameVersionRepository.GetByIdAsync(command.Id, cancellationToken);
            if (gameVersionMaybe.HasNoValue)
            {
                return Result.Failure<GameVersionResponse>(DomainErrors.GameVersionEntity.NotFound(command.Id));
            }

            GameVersion gameVersion = gameVersionMaybe.Value;
            IReadOnlyList<GameVersion> registeredVersions =
                await _gameVersionRepository.GetAllAsync(cancellationToken);

            Result renumberResult = gameVersion.Renumber(versionResult.Value, registeredVersions);
            if (renumberResult.IsFailure)
            {
                return Result.Failure<GameVersionResponse>(renumberResult.Error);
            }

            await _unitOfWork.SaveChangesAsync(cancellationToken);

            // The file holds no version number, so it stays the same. The worker also counts the home page
            // numbers after each rebuild, and they show this number (ADR-0021).
            _rebuildScheduler.Schedule(SupportedLanguages.Polish);

            return Result.Success(new GameVersionResponse(
                gameVersion.Id,
                gameVersion.LotroNotationVersion.Value,
                gameVersion.DetectedAt,
                gameVersion.Status));
        }

        public Handler(
            IValidator<Command> validator,
            IGameVersionRepository gameVersionRepository,
            IUnitOfWork unitOfWork,
            ITranslationFileRebuildScheduler rebuildScheduler)
        {
            _validator = validator;
            _gameVersionRepository = gameVersionRepository;
            _unitOfWork = unitOfWork;
            _rebuildScheduler = rebuildScheduler;
        }
    }

    public void MapEndpoint(IEndpointRouteBuilder endpointRouteBuilder)
    {
        endpointRouteBuilder.MapPut("/api/v1/game-versions/{id:guid}/version", async (
                Guid id,
                RenumberGameVersionRequest request,
                ICommandHandler<Command, Result<GameVersionResponse>> handler,
                CancellationToken cancellationToken) =>
            {
                Command command = new(GameVersionId.FromValue(id), request.Version);

                Result<GameVersionResponse> result = await handler.Handle(command, cancellationToken);

                return result.IsSuccess
                    ? Results.Ok(result.Value)
                    : Results.Problem(result.Error.ToProblemDetails());
            })
            .WithName(nameof(RenumberGameVersion))
            .WithTags("GameVersions")
            .RequireAuthorization(AuthorizationPolicies.RequireAdminRole)
            .Produces<GameVersionResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }
}
