using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Guards;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.Entities;

public sealed class GameVersion : AggregateRoot<GameVersionId>
{
    public LotroNotationVersion LotroNotationVersion { get; private set; }
    public DateTimeOffset DetectedAt { get; }
    public GameVersionStatus Status { get; private set; }

    /// <summary>
    /// Marking a processed version again changes nothing (spec 0001). A superseded version is refused,
    /// because it was skipped on purpose.
    /// </summary>
    public Result MarkAsProcessed()
    {
        if (Status is GameVersionStatus.Superseded)
        {
            return Result.Failure(DomainErrors.GameVersionEntity.SupersededCannotBeProcessed(Id));
        }

        Status = GameVersionStatus.Processed;

        return Result.Success();
    }

    /// <summary>
    /// Called for every older unprocessed version when a newer one is processed (spec 0001). Marking a
    /// superseded version again changes nothing. A processed version is refused, because finished work is
    /// never undone.
    /// </summary>
    public Result MarkSuperseded()
    {
        if (Status is GameVersionStatus.Processed)
        {
            return Result.Failure(DomainErrors.GameVersionEntity.ProcessedCannotBeSuperseded(Id));
        }

        Status = GameVersionStatus.Superseded;

        return Result.Success();
    }

    /// <summary>
    /// A processed version had an import run against it, so translations point at it (spec 0001). Any
    /// other version can be deleted to free its number (#624). The delete handler also checks that no
    /// translation points at it; this aggregate owns only the status rule.
    /// </summary>
    public Result EnsureCanBeDeleted()
    {
        // Written as "these statuses may be deleted", not as "anything except Processed", so a new
        // status is never deletable by accident.
        if (Status is not (GameVersionStatus.Unprocessed or GameVersionStatus.Superseded))
        {
            return Result.Failure(DomainErrors.GameVersionEntity.ProcessedCannotBeDeleted(Id));
        }

        return Result.Success();
    }

    /// <summary>
    /// Corrects a number that was typed wrong, on a version of any status (ADR-0089). Nothing else has to
    /// change, because translations point at this version by its id. The registration dates show where the
    /// version belongs, because its own number cannot.
    /// </summary>
    public Result Renumber(
        LotroNotationVersion version,
        IReadOnlyCollection<GameVersion> registeredVersions)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(registeredVersions);

        // A repeated request sends the number this version already has.
        if (version == LotroNotationVersion)
        {
            return Result.Success();
        }

        // This version is in the registry too, but it is neither earlier nor later than itself.
        Result fitResult = EnsureNumberFits(
            version,
            registeredVersions,
            earlierVersions: registeredVersions.Where(registered => registered.DetectedAt < DetectedAt),
            laterVersions: registeredVersions.Where(registered => registered.DetectedAt > DetectedAt));
        if (fitResult.IsFailure)
        {
            return fitResult;
        }

        LotroNotationVersion = version;

        return Result.Success();
    }

    /// <summary>
    /// Game versions only move forward, so a new number must be higher than every registered one
    /// (ADR-0089). The caller passes the whole registry: with an empty list there is nothing to compare
    /// with, and any number is accepted.
    /// </summary>
    public static Result<GameVersion> Create(
        LotroNotationVersion version,
        DateTimeOffset detectedAt,
        IReadOnlyCollection<GameVersion> registeredVersions)
    {
        ArgumentNullException.ThrowIfNull(version);
        Ensure.NotEmpty(detectedAt);
        ArgumentNullException.ThrowIfNull(registeredVersions);

        Result fitResult = EnsureNumberFits(
            version,
            registeredVersions,
            earlierVersions: registeredVersions,
            laterVersions: []);
        if (fitResult.IsFailure)
        {
            return Result.Failure<GameVersion>(fitResult.Error);
        }

        GameVersion instance = new(GameVersionId.Create(), version, detectedAt);

        return Result.Success(instance);
    }

    private GameVersion(
        GameVersionId id,
        LotroNotationVersion version,
        DateTimeOffset detectedAt) : base(id)
    {
        LotroNotationVersion = version;
        DetectedAt = detectedAt;
        Status = GameVersionStatus.Unprocessed;
    }

    private GameVersion()
    {
        LotroNotationVersion = null!;
    }

    private static Result EnsureNumberFits(
        LotroNotationVersion version,
        IReadOnlyCollection<GameVersion> registeredVersions,
        IEnumerable<GameVersion> earlierVersions,
        IEnumerable<GameVersion> laterVersions)
    {
        if (registeredVersions.Any(registered => registered.LotroNotationVersion == version))
        {
            return Result.Failure(DomainErrors.GameVersionEntity.VersionAlreadyRegistered(version.Value));
        }

        LotroNotationVersion? highestEarlier = earlierVersions.Max(earlier => earlier.LotroNotationVersion);
        if (highestEarlier is not null && version < highestEarlier)
        {
            return Result.Failure(
                DomainErrors.GameVersionEntity.NotHigherThanEarlierVersions(version, highestEarlier));
        }

        LotroNotationVersion? lowestLater = laterVersions.Min(later => later.LotroNotationVersion);
        if (lowestLater is not null && version > lowestLater)
        {
            return Result.Failure(
                DomainErrors.GameVersionEntity.NotLowerThanLaterVersions(version, lowestLater));
        }

        return Result.Success();
    }
}
