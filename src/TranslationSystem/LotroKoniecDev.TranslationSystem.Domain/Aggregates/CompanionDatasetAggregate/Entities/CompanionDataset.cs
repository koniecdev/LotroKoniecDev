using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Guards;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CompanionDatasetAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CompanionDatasetAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.CompanionDatasetAggregate.Entities;

/// <summary>
/// The record of one import of LOTRO Companion files: who sent which data, when, and how much of it.
/// Rows are only added (spec 0008).
/// </summary>
public sealed class CompanionDataset : AggregateRoot<CompanionDatasetId>
{
    private readonly List<CompanionKindCounts> _perKind;

    public CompanionDatasetLabel Label { get; }
    public IReadOnlyCollection<CompanionKindCounts> PerKind => _perKind.AsReadOnly();
    public DateTimeOffset ImportedAt { get; }
    public TranslatorId ImportedById { get; }

    public static Result<CompanionDataset> Create(
        CompanionDatasetLabel label,
        IReadOnlyCollection<CompanionKindCounts> perKind,
        TranslatorId importedById,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(perKind);
        Ensure.NotEmpty(importedById);
        Ensure.NotEmpty(now);

        // Our own code builds this list, after it refused an upload with no data (spec 0008).
        if (perKind.Count is 0)
        {
            throw new ArgumentException("An import has at least one kind.", nameof(perKind));
        }

        if (perKind.Contains(null!))
        {
            throw new ArgumentException("The counts of a kind must not be null.", nameof(perKind));
        }

        if (perKind.DistinctBy(counts => counts.Kind).Count() != perKind.Count)
        {
            throw new ArgumentException("A kind can have only one set of counts.", nameof(perKind));
        }

        CompanionDataset instance = new(CompanionDatasetId.Create(), label, [.. perKind], importedById, now);

        return Result.Success(instance);
    }

    private CompanionDataset(
        CompanionDatasetId id,
        CompanionDatasetLabel label,
        List<CompanionKindCounts> perKind,
        TranslatorId importedById,
        DateTimeOffset now) : base(id)
    {
        Label = label;
        _perKind = perKind;
        ImportedById = importedById;
        ImportedAt = now;
    }

    private CompanionDataset()
    {
        Label = null!;
        _perKind = [];
    }
}
