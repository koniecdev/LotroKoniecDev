using System.Diagnostics;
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
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Repositories;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CompanionDatasetAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CompanionDatasetAggregate.Repositories;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CompanionDatasetAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.Abstractions;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using OpenTelemetry;

namespace LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;

/// <summary>
/// Imports a zip of LOTRO Companion files into the catalog (spec 0008, ADR-0086). Each kind in the zip replaces
/// all entries of that kind, and every other kind keeps its data. All of it lands or none of it does. It never
/// touches a translation, so it schedules no rebuild of the players' file, only a new count of the progress (#1968).
/// </summary>
internal sealed partial class ImportCatalog : IEndpoint
{
    /// <summary>
    /// <paramref name="ZipStream"/> must support seeking, because a zip keeps its list of files at the end.
    /// </summary>
    internal sealed record Command(Stream ZipStream, string? DatasetLabel) : ICommand<Result<CatalogImportSummary>>;

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(command => command.ZipStream)
                .NotNull();
        }
    }

    internal sealed partial class Handler : ICommandHandler<Command, Result<CatalogImportSummary>>
    {
        /// <summary>
        /// The change tracker holds one group, not the whole kind. An entry is one row, and so is each of its texts:
        /// it can have 1 or 1,000 of them. A bigger group is not faster (ADR-0086, amendment of 2026-12-29).
        /// </summary>
        private const int RowsPerSave = 2_000;

        private readonly IValidator<Command> _validator;
        private readonly ITranslatorProvisioner _translatorProvisioner;
        private readonly ICatalogEntryRepository _catalogEntryRepository;
        private readonly ICompanionDatasetRepository _companionDatasetRepository;
        private readonly IApplicationReadDbContext _readDbContext;
        private readonly IUnitOfWork _unitOfWork;
        private readonly ICatalogProgressRefreshScheduler _progressRefreshScheduler;
        private readonly TimeProvider _timeProvider;
        private readonly CatalogImportSettings _settings;
        private readonly ILogger<Handler> _logger;

        public async ValueTask<Result<CatalogImportSummary>> Handle(Command command, CancellationToken cancellationToken)
        {
            ValidationResult validationResult = await _validator.ValidateAsync(command, cancellationToken);
            if (!validationResult.IsValid)
            {
                string message = string.Join("; ", validationResult.Errors.Select(failure => failure.ErrorMessage));
                return Result.Failure<CatalogImportSummary>(
                    new Error("CatalogImport.Validation", message, TypeOfError.Validation));
            }

            Result<CompanionDatasetLabel> labelResult = CompanionDatasetLabel.Create(command.DatasetLabel ?? string.Empty);
            if (labelResult.IsFailure)
            {
                return Result.Failure<CatalogImportSummary>(labelResult.Error);
            }

            // Commits the caller's Translator row before the foreign key is written (ADR-0004).
            Result<TranslatorId> provisionResult = await _translatorProvisioner.ProvisionCurrentAsync(cancellationToken);
            if (provisionResult.IsFailure)
            {
                return Result.Failure<CatalogImportSummary>(provisionResult.Error);
            }

            Stopwatch stopwatch = Stopwatch.StartNew();
            Result<CompanionUpload> uploadResult =
                await CompanionZipReader.ReadAsync(command.ZipStream, _settings.MaxUnpackedBytes, cancellationToken);
            if (uploadResult.IsFailure)
            {
                return Result.Failure<CatalogImportSummary>(uploadResult.Error);
            }

            CompanionUpload upload = uploadResult.Value;
            long readMilliseconds = stopwatch.ElapsedMilliseconds;

            stopwatch.Restart();
            CompanionDataset dataset;
            IReadOnlyCollection<CatalogCategoryCount> categoriesBefore;
            try
            {
                (dataset, categoriesBefore) = await ReplaceKindsAsync(upload, labelResult.Value, provisionResult.Value, cancellationToken);
            }
            catch
            {
                await RefreshStatisticsAfterAFailureAsync();
                throw;
            }
            finally
            {
                // After a failure too: the commit can have landed and only its answer was lost. A good commit is
                // followed at once, with no await in between (ADR-0021).
                _progressRefreshScheduler.ScheduleCatalogCount();
            }

            long writeMilliseconds = stopwatch.ElapsedMilliseconds;

            LogCatalogImported(_logger, dataset.Id.Value, DescribeCounts(dataset), readMilliseconds, writeMilliseconds);

            return Result.Success(new CatalogImportSummary(
                dataset.Label.Value,
                [.. dataset.PerKind.Select(counts => new CatalogKindImportSummary(
                    counts.Kind.ToString(), counts.Entries, counts.Slots, counts.MatchedSlots, counts.DanglingSlots))],
                [.. upload.Warnings, .. CatalogCategoryNotices.Of(upload.Kinds, categoriesBefore)]));
        }

        public Handler(
            IValidator<Command> validator,
            ITranslatorProvisioner translatorProvisioner,
            ICatalogEntryRepository catalogEntryRepository,
            ICompanionDatasetRepository companionDatasetRepository,
            IApplicationReadDbContext readDbContext,
            IUnitOfWork unitOfWork,
            ICatalogProgressRefreshScheduler progressRefreshScheduler,
            TimeProvider timeProvider,
            IOptions<CatalogImportSettings> settings,
            ILogger<Handler> logger)
        {
            _validator = validator;
            _translatorProvisioner = translatorProvisioner;
            _catalogEntryRepository = catalogEntryRepository;
            _companionDatasetRepository = companionDatasetRepository;
            _readDbContext = readDbContext;
            _unitOfWork = unitOfWork;
            _progressRefreshScheduler = progressRefreshScheduler;
            _timeProvider = timeProvider;
            _settings = settings.Value;
            _logger = logger;
        }

        /// <summary>
        /// One transaction. The retrying strategy may run it again from the start, with the same entries. The second
        /// value holds the categories of the catalog before the import.
        /// </summary>
        private async Task<(CompanionDataset Dataset, IReadOnlyCollection<CatalogCategoryCount> CategoriesBefore)> ReplaceKindsAsync(
            CompanionUpload upload,
            CompanionDatasetLabel label,
            TranslatorId importedById,
            CancellationToken cancellationToken)
        {
            CompanionDataset? dataset = null;

            // Out here like the dataset: when only the answer of a commit was lost, the next attempt reads nothing.
            IReadOnlyCollection<CatalogCategoryCount> categoriesBefore = [];

            await _unitOfWork.ExecuteInTransactionAsync(
                async transactionToken =>
                {
                    // A retry must start empty, so nothing from a rolled-back attempt is saved twice.
                    _unitOfWork.ClearChangeTracker();

                    await _companionDatasetRepository.WaitForOtherImportsAsync(transactionToken);

                    // The commit of an earlier attempt landed, and only its answer was lost. After the lock, because
                    // then that transaction has surely ended.
                    if (dataset is not null
                        && await _companionDatasetRepository.ExistsAsync(dataset.Id, transactionToken))
                    {
                        return;
                    }

                    // After the lock too: the newest row is the data we have, also when this import had to wait.
                    DateTimeOffset now = _timeProvider.GetUtcNow();
                    categoriesBefore = await CatalogCategoryCounts.ReadAsync(_readDbContext, transactionToken);

                    List<CompanionKindCounts> perKind = [];
                    foreach (CompanionKindUpload kind in upload.Kinds)
                    {
                        perKind.Add(await ReplaceKindAsync(kind, transactionToken));
                    }

                    await _catalogEntryRepository.RefreshQueryPlannerStatisticsAsync(transactionToken);

                    dataset = CompanionDataset.Create(label, perKind, importedById, now).Value;
                    _companionDatasetRepository.Insert(dataset);
                },
                cancellationToken);

            return (dataset!, categoriesBefore);
        }

        /// <summary>
        /// A failed import can leave its own number of rows in the statistics, and the list is then too slow to
        /// answer (ADR-0086). A best effort, because the caller must get the error of the import itself.
        /// </summary>
        private async Task RefreshStatisticsAfterAFailureAsync()
        {
            try
            {
                // Not the token of the request: a caller who left may be the reason for the failure.
                await _catalogEntryRepository.RefreshQueryPlannerStatisticsAsync(CancellationToken.None);
            }
            catch (Exception exception)
            {
                LogPlannerStatisticsNotRefreshed(_logger, exception);
            }
        }

        private async Task<CompanionKindCounts> ReplaceKindAsync(
            CompanionKindUpload kind,
            CancellationToken cancellationToken)
        {
            await _catalogEntryRepository.DeleteByKindAsync(kind.Kind, cancellationToken);

            // The database driver writes the whole SQL of a save into its trace, 44 million characters for one import.
            // The collector refuses such a message, together with the traces of every other request in it.
            using (SuppressInstrumentationScope.Begin())
            {
                foreach (List<CatalogEntry> entries in GroupForSaves(kind.Entries))
                {
                    _catalogEntryRepository.InsertRange(entries);
                    await _unitOfWork.SaveChangesAndClearAsync(cancellationToken);
                }
            }

            int matchedSlots = await _catalogEntryRepository.CountMatchedSlotsAsync(kind.Kind, cancellationToken);

            return CompanionKindCounts.Create(kind.Kind, kind.Entries.Count, kind.SlotCount, matchedSlots);
        }

        private static IEnumerable<List<CatalogEntry>> GroupForSaves(IReadOnlyList<CatalogEntry> entries)
        {
            List<CatalogEntry> group = [];
            int groupRows = 0;

            foreach (CatalogEntry entry in entries)
            {
                int entryRows = 1 + entry.TextSlots.Count;
                if (groupRows + entryRows > RowsPerSave)
                {
                    yield return group;
                    group = [];
                    groupRows = 0;
                }

                group.Add(entry);
                groupRows += entryRows;
            }

            yield return group;
        }

        private static string DescribeCounts(CompanionDataset dataset) =>
            string.Join("; ", dataset.PerKind.Select(counts =>
                $"{counts.Kind}: {counts.Entries} entries, {counts.Slots} slots, {counts.MatchedSlots} matched"));

        [LoggerMessage(EventId = EventIds.CatalogImportCompleted, Level = LogLevel.Information, Message = "Catalog import {DatasetId} done ({Counts}): read {ReadMs} ms, write {WriteMs} ms.")]
        private static partial void LogCatalogImported(ILogger logger, Guid datasetId, string counts, long readMs, long writeMs);

        [LoggerMessage(EventId = EventIds.CatalogPlannerStatisticsNotRefreshed, Level = LogLevel.Warning, Message = "A catalog import failed, and the planner statistics of the catalog tables could not be refreshed after it. The list of entries may be too slow to answer until the next import.")]
        private static partial void LogPlannerStatisticsNotRefreshed(ILogger logger, Exception exception);
    }

    public void MapEndpoint(IEndpointRouteBuilder endpointRouteBuilder)
    {
        // Replaces the API's own body limit from Program.cs and the form limit of the text import, for this
        // endpoint only.
        long maxUploadBytes = endpointRouteBuilder.ServiceProvider
            .GetRequiredService<IOptions<CatalogImportSettings>>().Value.MaxUploadBytes;

        endpointRouteBuilder.MapPost("/api/v1/catalog-entries/import", async (
                IFormFile file,
                [FromForm] string? datasetLabel,
                ICommandHandler<Command, Result<CatalogImportSummary>> handler,
                CancellationToken cancellationToken) =>
            {
                // ASP.NET buffers multipart files, so the stream can seek.
                await using Stream stream = file.OpenReadStream();

                Result<CatalogImportSummary> result =
                    await handler.Handle(new Command(stream, datasetLabel), cancellationToken);

                return result.IsSuccess
                    ? Results.Ok(result.Value)
                    : Results.Problem(result.Error.ToProblemDetails());
            })
            .WithName(nameof(ImportCatalog))
            .WithTags("CatalogEntries")
            .RequireAuthorization(AuthorizationPolicies.RequireAdminRole)
            .DisableAntiforgery()
            .WithMetadata(new RequestSizeLimitAttribute(maxUploadBytes))
            .WithFormOptions(multipartBodyLengthLimit: maxUploadBytes)
            .Produces<CatalogImportSummary>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }
}
