using LotroKoniecDev.SharedKernel.Guards;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CompanionDatasetAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;

namespace LotroKoniecDev.TranslationSystem.Persistence.Catalog;

/// <summary>
/// The record of one import of LOTRO Companion files: who sent which data, when, and how much of it.
/// Rows are only added (spec 0008).
/// </summary>
public sealed class CompanionDataset
{
    public const int LabelMaxLength = 100;

    public CompanionDatasetId Id { get; }

    /// <summary>
    /// What the admin called the upload, such as <c>Update 50.4</c>.
    /// </summary>
    public string Label { get; }

    /// <summary>
    /// One JSON column (ADR-0086). A <see cref="List{T}"/>, because EF cannot map a read-only list to JSON.
    /// </summary>
    public List<CompanionKindCounts> PerKind { get; }

    public DateTimeOffset ImportedAt { get; }
    public TranslatorId ImportedById { get; }

    public static Result<CompanionDataset> Create(
        string label,
        IReadOnlyCollection<CompanionKindCounts> perKind,
        TranslatorId importedById,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(perKind);
        Ensure.NotEmpty(importedById);
        Ensure.NotEmpty(now);

        if (perKind.DistinctBy(counts => counts.Kind).Count() != perKind.Count)
        {
            throw new ArgumentException("A kind can have only one set of counts.", nameof(perKind));
        }

        label = UnsupportedCharacters.RemoveFrom(label);

        if (string.IsNullOrWhiteSpace(label))
        {
            return Result.Failure<CompanionDataset>(DomainErrors.CompanionDataset.LabelProperty.NullOrEmpty);
        }

        label = label.Trim();

        if (label.Length > LabelMaxLength)
        {
            return Result.Failure<CompanionDataset>(
                DomainErrors.CompanionDataset.LabelProperty.LongerThanAllowed(LabelMaxLength));
        }

        CompanionDataset instance = new(CompanionDatasetId.Create(), label, [.. perKind], importedById, now);

        return Result.Success(instance);
    }

    private CompanionDataset(
        CompanionDatasetId id,
        string label,
        List<CompanionKindCounts> perKind,
        TranslatorId importedById,
        DateTimeOffset now)
    {
        Id = id;
        Label = label;
        PerKind = perKind;
        ImportedById = importedById;
        ImportedAt = now;
    }

    private CompanionDataset()
    {
        Label = null!;
        PerKind = null!;
    }
}
