using System.Data;
using System.Runtime.CompilerServices;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Repositories;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Services;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LotroKoniecDev.TranslationSystem.Persistence.DomainRepositories;

internal sealed class TranslationRepository : GenericRepository<Translation, TranslationId>, ITranslationRepository
{
    /// <summary>
    /// The full-catalog stream (up to 2M rows from a small container to a remote Postgres) needs more
    /// than the 30 s default (spec 0006). While streaming, Npgsql applies it to each network read, so
    /// it limits one stall, not the whole scan.
    /// </summary>
    private static readonly TimeSpan SourceDigestReadTimeout = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Must match <c>TranslationConfiguration</c> and <c>TranslationProposalConfiguration</c>, like the
    /// <c>COPY</c> list in <c>BulkTranslationInserter</c> (ADR-0011); the import integration tests fail if it
    /// drifts. The last column holds the row's older approved texts (#1901). It comes from a join, because a
    /// lookup per row takes twice the time once most rows have a live text.
    /// </summary>
    private const string SourceDigestQuery =
        $"""
         SELECT t."Id", t."FileId", t."GossipId", t."SourceText", t."ArgsOrder", t."ArgsId", t."Status", t."RemovedInVersion", t."TranslatedText", older."Texts"
         FROM translation."Translations" t
         LEFT JOIN (
             SELECT p."TranslationId", array_agg(p."Text") AS "Texts"
             FROM translation."TranslationProposals" p
             JOIN translation."Translations" r ON r."Id" = p."TranslationId" AND r."LiveProposalId" <> p."Id"
             WHERE p."Outcome" = '{nameof(TranslationProposalOutcome.Approved)}'
             GROUP BY p."TranslationId") older ON older."TranslationId" = t."Id"
         """;

    public TranslationRepository(ApplicationWriteDbContext db) : base(db)
    {
    }

    /// <summary>
    /// Raw Npgsql, not EF: with retry-on-failure on, EF buffers the whole result set in memory, which
    /// ran out of memory on the 792k-row re-import. So this read gives up the retry. It runs before
    /// any write, so a temporary fault only fails the request and the admin uploads again (spec 0006).
    /// </summary>
    public async IAsyncEnumerable<StoredSourceDigest> StreamSourceDigestsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // The write context's own connection, like the COPY inserter.
        NpgsqlConnection connection = (NpgsqlConnection)DbContext.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken);
        }

        await using NpgsqlCommand command = new(SourceDigestQuery, connection);
        command.CommandTimeout = (int)SourceDigestReadTimeout.TotalSeconds;

        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            string text = reader.GetString(3);
            string? argsOrder = reader.IsDBNull(4) ? null : reader.GetString(4);
            string? argsId = reader.IsDBNull(5) ? null : reader.GetString(5);
            string? translatedText = reader.IsDBNull(8) ? null : reader.GetString(8);
            string[] olderTexts = reader.IsDBNull(9) ? [] : reader.GetFieldValue<string[]>(9);

            yield return new StoredSourceDigest(
                TranslationId.FromValue(reader.GetGuid(0)),
                new FragmentKeyValue(reader.GetInt32(1), reader.GetInt64(2)),
                SourceHash.Compute(text, argsOrder, argsId),
                SourceHash.ComputeEcho(translatedText, argsOrder, argsId),
                Enum.Parse<TranslationStatus>(reader.GetString(6)),
                !reader.IsDBNull(7),
                olderTexts.Select(olderText => SourceHash.Compute(olderText, argsOrder, argsId)).ToArray());
        }
    }

    public async Task<IReadOnlyList<Translation>> GetByIdsAsync(
        IReadOnlyList<TranslationId> ids,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);

        if (ids.Count == 0)
        {
            return [];
        }

        List<Translation> translations = await DbContext.Set<Translation>()
            .Where(translation => ids.Contains(translation.Id))
            .ToListAsync(cancellationToken);

        return translations;
    }

    public async Task<IReadOnlyList<Translation>> GetUntranslatedPageAsync(
        FragmentKey? after,
        int count,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);

        IQueryable<Translation> untranslated = DbContext.Set<Translation>()
            .Where(translation => translation.Status == TranslationStatus.Untranslated);

        if (after is not null)
        {
            int fileId = after.FileId;
            long gossipId = after.GossipId;

            // Not "FileId > x or (FileId = x and GossipId > y)": PostgreSQL uses that form only as a filter, so
            // every page would walk the index from its start.
            untranslated = untranslated.Where(translation => translation.FragmentKey.FileId >= fileId
                && (translation.FragmentKey.FileId > fileId || translation.FragmentKey.GossipId > gossipId));
        }

        List<Translation> translations = await untranslated
            .OrderBy(translation => translation.FragmentKey.FileId)
            .ThenBy(translation => translation.FragmentKey.GossipId)
            .Take(count)
            .ToListAsync(cancellationToken);

        return translations;
    }

    public async Task<IReadOnlyList<Translation>> GetRowsToFillAsync(
        TranslationSource source,
        TranslationId exceptId,
        string storedText,
        CancellationToken cancellationToken)
    {
        List<Translation> translations = await RowsToFill(source, exceptId, storedText)
            .ToListAsync(cancellationToken);

        return translations;
    }

    public async Task<RowsToFillCount> CountRowsToFillAsync(
        TranslationSource source,
        TranslationId exceptId,
        string storedText,
        CancellationToken cancellationToken)
    {
        // One statement for both numbers. With no such row the group is missing, and the default is two zeros.
        RowsToFillCount count = await RowsToFill(source, exceptId, storedText)
            .GroupBy(_ => 1)
            .Select(rows => new RowsToFillCount(
                rows.Count(),
                rows.Count(translation => translation.Status == TranslationStatus.Draft)))
            .SingleOrDefaultAsync(cancellationToken);

        return count;
    }

    public async Task<Maybe<TranslationProposal>> GetProposalAsync(
        TranslationId translationId,
        TranslationProposalId proposalId,
        CancellationToken cancellationToken)
    {
        TranslationProposal? proposal = await DbContext.Set<TranslationProposal>()
            .AsNoTracking()
            .FirstOrDefaultAsync(
                proposal => proposal.Id == proposalId && proposal.TranslationId == translationId,
                cancellationToken);

        return Maybe<TranslationProposal>.From(proposal);
    }

    public void InsertRange(IEnumerable<Translation> translations)
    {
        ArgumentNullException.ThrowIfNull(translations);

        DbContext.Set<Translation>().AddRange(translations);
    }

    public async Task<bool> AnyReferencesGameVersionAsync(GameVersionId gameVersionId, CancellationToken cancellationToken)
    {
        bool referenced = await DbContext.Set<Translation>()
            .AnyAsync(
                translation => translation.IntroducedInVersion == gameVersionId
                    || translation.LastSourceChangeInVersion == gameVersionId
                    || translation.RemovedInVersion == gameVersionId,
                cancellationToken);

        return referenced;
    }

    /// <summary>
    /// The one rule the count and the load share, so they cannot disagree. The two statuses leave out a row with
    /// nothing to translate, which takes no Polish (#1421). A draft has nothing live, so its
    /// <see cref="Translation.TranslatedText"/> is the waiting text. C# == and != are null-safe in EF Core: a
    /// NULL args column matches a null value, and an empty row differs from every text.
    /// </summary>
    private IQueryable<Translation> RowsToFill(TranslationSource source, TranslationId exceptId, string storedText)
    {
        ArgumentNullException.ThrowIfNull(source);

        string text = source.Text;
        string? argsOrder = source.ArgsOrder;
        string? argsId = source.ArgsId;

        return DbContext.Set<Translation>()
            .Where(translation => translation.Id != exceptId
                && translation.RemovedInVersion == null
                && (translation.Status == TranslationStatus.Untranslated || translation.Status == TranslationStatus.Draft)
                && translation.TranslatedText != storedText
                && translation.Source.Text == text
                && translation.Source.ArgsOrder == argsOrder
                && translation.Source.ArgsId == argsId);
    }
}
