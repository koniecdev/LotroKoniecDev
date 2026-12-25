using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.CompanionDatasetAggregate.ValueObjects;

/// <summary>
/// What the admin called the upload, such as <c>Update 50.4</c>.
/// </summary>
public sealed class CompanionDatasetLabel : ValueObject
{
    public const int MaxLength = 100;

    public string Value { get; }

    public override string ToString() => Value;

    public static Result<CompanionDatasetLabel> Create(string value)
    {
        value = UnsupportedCharacters.RemoveFrom(value);

        if (string.IsNullOrWhiteSpace(value))
        {
            return Result.Failure<CompanionDatasetLabel>(DomainErrors.CompanionDataset.LabelProperty.NullOrEmpty);
        }

        value = value.Trim();

        if (value.Length > MaxLength)
        {
            return Result.Failure<CompanionDatasetLabel>(DomainErrors.CompanionDataset.LabelProperty.LongerThanAllowed);
        }

        CompanionDatasetLabel instance = new(value);

        return Result.Success(instance);
    }

    private CompanionDatasetLabel(string value)
    {
        Value = value;
    }

    protected override IEnumerable<object> GetAtomicValues()
    {
        yield return Value;
    }
}
