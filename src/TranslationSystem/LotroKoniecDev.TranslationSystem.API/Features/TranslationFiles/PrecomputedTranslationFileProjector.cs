using System.Security.Cryptography;
using System.Text;
using LotroKoniecDev.TranslationSystem.API.Parsing;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Services;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.Abstractions;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Projections;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.TranslationSystem.API.Features.TranslationFiles;

/// <summary>
/// <see cref="SourceText"/> is there only to be hashed into the row's <c>source_digest</c> (ADR-0047).
/// </summary>
internal sealed record ArtifactSourceRow(
    TranslationId Id,
    int FileId,
    long GossipId,
    string TranslatedText,
    string SourceText,
    string? ArgsOrder,
    string? ArgsId,
    GameVersionId? LastSourceChangeInVersion);

internal sealed record ApprovedProposalText(TranslationId TranslationId, string Text, DateTimeOffset DecidedAt);

/// <summary>
/// Builds the translation file from the rows approved right now (spec 0001). One rebuild runs at a time,
/// so each sees a consistent set of approved rows; that gate, like the worker's queue, assumes a single
/// API instance (ADR-0021).
/// </summary>
internal sealed class PrecomputedTranslationFileProjector : IPrecomputedTranslationFileProjector
{
    private const char ArgsPositionSeparator = '-';

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly CurrentTranslationFileHash _currentHash;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public PrecomputedTranslationFileProjector(IServiceScopeFactory scopeFactory, CurrentTranslationFileHash currentHash)
    {
        _scopeFactory = scopeFactory;
        _currentHash = currentHash;
    }

    public async Task RebuildAsync(string language, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(language);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            IApplicationReadDbContext readDbContext = scope.ServiceProvider.GetRequiredService<IApplicationReadDbContext>();
            IPrecomputedTranslationFileStore fileStore = scope.ServiceProvider.GetRequiredService<IPrecomputedTranslationFileStore>();
            IUnitOfWork unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            ITranslationFileSerializer serializer = scope.ServiceProvider.GetRequiredService<ITranslationFileSerializer>();
            TimeProvider timeProvider = scope.ServiceProvider.GetRequiredService<TimeProvider>();

            // Read before the rows, so no older text in this file is newer than the live text next to it.
            // A rebuild that an approve or an import schedules catches up with what it missed.
            Dictionary<GameVersionId, DateTimeOffset> versionDetectedTimes = await readDbContext.GameVersions
                .ToDictionaryAsync(version => version.Id, version => version.DetectedAt, cancellationToken);
            Dictionary<TranslationId, List<ApprovedProposalText>> approvedTextsByRow =
                await ReadApprovedTextsAsync(readDbContext, cancellationToken);

            // The RemovedInVersion check is needed: a soft-removed row keeps its Approved status. The
            // source rows are streamed, so each English text is dropped once hashed (ADR-0047).
            List<ArtifactRow> rows = [];

            IAsyncEnumerable<ArtifactSourceRow> sourceRows = readDbContext.Translations
                .Where(translation => translation.Status == TranslationStatus.Approved && translation.RemovedInVersion == null)
                .OrderBy(translation => translation.FileId)
                .ThenBy(translation => translation.GossipId)
                .Select(translation => new ArtifactSourceRow(
                    translation.Id,
                    translation.FileId,
                    translation.GossipId,
                    translation.TranslatedText!,
                    translation.SourceText,
                    translation.ArgsOrder,
                    translation.ArgsId,
                    translation.LastSourceChangeInVersion))
                .AsAsyncEnumerable();

            await foreach (ArtifactSourceRow sourceRow in sourceRows.WithCancellation(cancellationToken))
            {
                rows.Add(new ArtifactRow(
                    sourceRow.FileId,
                    sourceRow.GossipId,
                    sourceRow.TranslatedText,
                    sourceRow.ArgsOrder,
                    sourceRow.ArgsId,
                    SourceHash.Compute(sourceRow.SourceText, sourceRow.ArgsOrder, sourceRow.ArgsId).ToWireDigest())
                {
                    OlderDigests = OlderDigestsOf(sourceRow, approvedTextsByRow, versionDetectedTimes)
                });
            }

            string content = serializer.Serialize(rows);
            // A contract with the patcher: it goes out as the ETag, and the patcher refuses a download
            // whose hash differs (AUDIT-SEC-01).
            string contentHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
            DateTimeOffset now = timeProvider.GetUtcNow();

            bool refreshed = await fileStore.TryRefreshAsync(language, content, contentHash, now, cancellationToken);
            if (!refreshed)
            {
                fileStore.Insert(PrecomputedTranslationFile.Create(language, content, contentHash, now));
                await unitOfWork.SaveChangesAsync(cancellationToken);
            }

            // Only after the save: a rebuild that failed must leave the hash of the file that is still stored.
            _currentHash.Set(language, contentHash);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Only the approved texts of rows that go into the file. A read on the read side, so no aggregate
    /// load brings older proposals (ADR-0078 §2).
    /// </summary>
    private static async Task<Dictionary<TranslationId, List<ApprovedProposalText>>> ReadApprovedTextsAsync(
        IApplicationReadDbContext readDbContext,
        CancellationToken cancellationToken)
    {
        List<ApprovedProposalText> approvedTexts = await readDbContext.TranslationProposals
            .Where(proposal => proposal.Outcome == TranslationProposalOutcome.Approved && proposal.DecidedAt != null)
            .Where(proposal => readDbContext.Translations.Any(translation =>
                translation.Id == proposal.TranslationId
                && translation.Status == TranslationStatus.Approved
                && translation.RemovedInVersion == null))
            .Select(proposal => new ApprovedProposalText(proposal.TranslationId, proposal.Text, proposal.DecidedAt!.Value))
            .ToListAsync(cancellationToken);

        return approvedTexts
            .GroupBy(approvedText => approvedText.TranslationId)
            .ToDictionary(group => group.Key, group => group.ToList());
    }

    /// <summary>
    /// The row's older approved texts, hashed the way the patcher hashes a fragment that holds them
    /// (ADR-0047, amendment of 2026-12-19). After an English change only the texts decided since the
    /// version that brought it was registered count, so a text written for an older English does not open
    /// a fragment that holds a newer one; texts approved between that registration and the import are the
    /// known exception. The live text and the English itself are left out: the patcher already admits both.
    /// </summary>
    private static IReadOnlyList<string> OlderDigestsOf(
        ArtifactSourceRow sourceRow,
        Dictionary<TranslationId, List<ApprovedProposalText>> approvedTextsByRow,
        Dictionary<GameVersionId, DateTimeOffset> versionDetectedTimes)
    {
        if (!approvedTextsByRow.TryGetValue(sourceRow.Id, out List<ApprovedProposalText>? approvedTexts))
        {
            return [];
        }

        DateTimeOffset? cutoff = null;
        if (sourceRow.LastSourceChangeInVersion is { } changedInVersion)
        {
            // A version registered after the read above. The import that points the row at it schedules
            // another rebuild.
            if (!versionDetectedTimes.TryGetValue(changedInVersion, out DateTimeOffset detectedAt))
            {
                return [];
            }

            cutoff = detectedAt;
        }

        // The patcher counts the fragment's arguments, which are the English's. The file's args_order may
        // one day hold a translator's order instead (#1532), so it is never the source of the count.
        int argumentCount = CountArguments(sourceRow.ArgsOrder);
        string liveDigest = SourceHash.ComputeExportForm(sourceRow.TranslatedText, argumentCount).ToWireDigest();
        string englishDigest = SourceHash.ComputeExportForm(sourceRow.SourceText, argumentCount).ToWireDigest();

        return approvedTexts
            .Where(approvedText => cutoff is null || approvedText.DecidedAt >= cutoff)
            .Select(approvedText => SourceHash.ComputeExportForm(approvedText.Text, argumentCount).ToWireDigest())
            .Where(digest => digest != liveDigest && digest != englishDigest)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    private static int CountArguments(string? sourceArgsOrder) =>
        sourceArgsOrder is null ? 0 : sourceArgsOrder.Split(ArgsPositionSeparator).Length;
}
