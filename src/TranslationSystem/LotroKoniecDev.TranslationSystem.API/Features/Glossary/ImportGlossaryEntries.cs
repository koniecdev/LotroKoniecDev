using FluentValidation;
using FluentValidation.Results;
using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Enums;
using LotroKoniecDev.SharedKernel.Messaging;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.API.Auth;
using LotroKoniecDev.TranslationSystem.API.Auth.Provisioning;
using LotroKoniecDev.TranslationSystem.API.Common;
using LotroKoniecDev.TranslationSystem.API.ExceptionHandlers;
using LotroKoniecDev.TranslationSystem.API.Extensions;
using LotroKoniecDev.TranslationSystem.Contracts.Glossary;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.Repositories;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.Abstractions;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.API.Features.Glossary;

/// <summary>
/// Loads the first agreed terms from a list (spec 0024). Each one goes through <see cref="GlossaryEntry"/>,
/// so it has an author and a history row like a term somebody typed. One bad entry refuses the whole list,
/// and a pair the glossary already has is left alone, so the same list can be sent twice.
/// </summary>
internal sealed class ImportGlossaryEntries : IEndpoint
{
    internal sealed record Command(IReadOnlyList<CreateGlossaryEntryRequest> Entries)
        : ICommand<Result<ImportGlossaryEntriesResponse>>;

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            // One problem for the whole list, never one for each element: a request can hold millions.
            RuleFor(command => command.Entries)
                .Cascade(CascadeMode.Stop)
                .NotEmpty()
                .Must(entries => entries.Count <= ImportGlossaryEntriesRequest.MaxEntries)
                .WithMessage($"One import can hold at most {ImportGlossaryEntriesRequest.MaxEntries} entries.")
                .Must(entries => entries.All(HasNoNull))
                .WithMessage("No entry and no Polish form can be null.");
        }
    }

    internal sealed class Handler : ICommandHandler<Command, Result<ImportGlossaryEntriesResponse>>
    {
        private readonly IValidator<Command> _validator;
        private readonly IGlossaryEntryRepository _glossaryEntryRepository;
        private readonly IUnitOfWork _unitOfWork;
        private readonly ITranslatorProvisioner _translatorProvisioner;
        private readonly IApplicationReadDbContext _readDbContext;
        private readonly TimeProvider _timeProvider;

        public async ValueTask<Result<ImportGlossaryEntriesResponse>> Handle(
            Command command,
            CancellationToken cancellationToken)
        {
            ValidationResult validationResult = await _validator.ValidateAsync(command, cancellationToken);
            if (!validationResult.IsValid)
            {
                string message = string.Join("; ", validationResult.Errors.Select(failure => failure.ErrorMessage));
                return Result.Failure<ImportGlossaryEntriesResponse>(
                    new Error("Glossary.Validation", message, TypeOfError.Validation));
            }

            Result<List<GlossaryEntryText>> textsResult = CreateTexts(command.Entries);
            if (textsResult.IsFailure)
            {
                return Result.Failure<ImportGlossaryEntriesResponse>(textsResult.Error);
            }

            // Commits the caller's Translator row before the foreign key is written (ADR-0004).
            Result<TranslatorId> provisionResult = await _translatorProvisioner.ProvisionCurrentAsync(cancellationToken);
            if (provisionResult.IsFailure)
            {
                return Result.Failure<ImportGlossaryEntriesResponse>(provisionResult.Error);
            }

            try
            {
                return await AddMissingAsync(textsResult.Value, provisionResult.Value, cancellationToken);
            }
            catch (DbUpdateException exception) when (GlossaryEntryConflictExceptionHandler.IsTakenPair(exception, out _))
            {
                // Another write added one of these pairs after they were read, maybe the first click of a double
                // click. The second try leaves it out, as it leaves out every pair that is there already.
                _unitOfWork.ClearChangeTracker();
                return await AddMissingAsync(textsResult.Value, provisionResult.Value, cancellationToken);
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

        private async Task<Result<ImportGlossaryEntriesResponse>> AddMissingAsync(
            List<GlossaryEntryText> texts, TranslatorId author, CancellationToken cancellationToken)
        {
            var livePairs = await _readDbContext.GlossaryEntries
                .Where(entry => !entry.IsRemoved)
                .Select(entry => new { entry.MatchText, entry.PolishTerm })
                .ToListAsync(cancellationToken);
            HashSet<(string MatchText, string PolishTerm)> knownPairs =
                [.. livePairs.Select(pair => (pair.MatchText, pair.PolishTerm))];

            DateTimeOffset now = _timeProvider.GetUtcNow();
            List<GlossaryEntry> added = [];
            foreach (GlossaryEntryText text in texts)
            {
                if (!knownPairs.Add((GlossaryTermText.LiteralOf(text.EnglishTerm.Value), text.PolishTerm.Value)))
                {
                    continue;
                }

                GlossaryEntry entry = GlossaryEntry.Create(text, author, now);
                _glossaryEntryRepository.Insert(entry);
                added.Add(entry);
            }

            if (added.Count > 0)
            {
                // One transaction, so the first history row tells for all of them whether a commit that ended
                // in a fault landed.
                GlossaryChangeId firstChangeId = added[0].NewChanges[^1].Id;
                await _unitOfWork.SaveChangesInTransactionAsync(
                    verifyCancellationToken => _readDbContext.GlossaryChanges
                        .AnyAsync(change => change.Id == firstChangeId, verifyCancellationToken),
                    cancellationToken);
            }

            return Result.Success(
                new ImportGlossaryEntriesResponse(added.Count, texts.Count - added.Count));
        }

        /// <summary>
        /// The error names the entry, because the list can hold hundreds of them.
        /// </summary>
        private static Result<List<GlossaryEntryText>> CreateTexts(IReadOnlyList<CreateGlossaryEntryRequest> entries)
        {
            List<GlossaryEntryText> texts = new(entries.Count);
            foreach (CreateGlossaryEntryRequest entry in entries)
            {
                Result<GlossaryEntryText> textResult = GlossaryEntryText.Create(
                    entry.EnglishTerm, entry.PolishTerm, entry.Note, entry.OtherPolishForms ?? [], entry.WarnsWhenMissing);
                if (textResult.IsFailure)
                {
                    return Result.Failure<List<GlossaryEntryText>>(new Error(
                        "Glossary.InvalidImportEntry",
                        $"Entry {texts.Count + 1} ('{StartOf(entry.EnglishTerm)}'): {textResult.Error.Message}",
                        TypeOfError.Validation));
                }

                texts.Add(textResult.Value);
            }

            return Result.Success(texts);
        }

        /// <summary>A missing quote in the file can put the rest of it into one term, and the page shows this text.</summary>
        private static string? StartOf(string? term) =>
            term is { Length: > GlossaryEnglishTerm.MaxLength } ? $"{term[..GlossaryEnglishTerm.MaxLength]}…" : term;
    }

    public void MapEndpoint(IEndpointRouteBuilder endpointRouteBuilder)
    {
        endpointRouteBuilder.MapPost("/api/v1/glossary/import", async (
                ImportGlossaryEntriesRequest request,
                ICommandHandler<Command, Result<ImportGlossaryEntriesResponse>> handler,
                CancellationToken cancellationToken) =>
            {
                Result<ImportGlossaryEntriesResponse> result =
                    await handler.Handle(new Command(request.Entries), cancellationToken);

                return result.IsSuccess
                    ? Results.Ok(result.Value)
                    : Results.Problem(result.Error.ToProblemDetails());
            })
            .WithName(nameof(ImportGlossaryEntries))
            .WithTags("Glossary")
            .RequireAuthorization(AuthorizationPolicies.RequireAdminRole)
            .Produces<ImportGlossaryEntriesResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }

    /// <summary>JSON can hold a null where the contract has none.</summary>
    private static bool HasNoNull(CreateGlossaryEntryRequest? entry) =>
        entry is not null && (entry.OtherPolishForms is null || entry.OtherPolishForms.All(form => form is not null));
}
