using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Services;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.ValueObjects;

public sealed class CatalogEntryCategory : ValueObject
{
    public const int MaxLength = 100;

    public string Value { get; }

    public override string ToString() => Value;

    public static Result<CatalogEntryCategory> Create(string value)
    {
        value = UnsupportedCharacters.RemoveFrom(value);

        if (string.IsNullOrWhiteSpace(value))
        {
            return Result.Failure<CatalogEntryCategory>(DomainErrors.CatalogEntry.CategoryProperty.Blank);
        }

        value = OneLineText.From(value);

        if (value.Length > MaxLength)
        {
            return Result.Failure<CatalogEntryCategory>(DomainErrors.CatalogEntry.CategoryProperty.LongerThanAllowed);
        }

        CatalogEntryCategory instance = new(value);

        return Result.Success(instance);
    }

    private CatalogEntryCategory(string value)
    {
        Value = value;
    }

    protected override IEnumerable<object> GetAtomicValues()
    {
        yield return Value;
    }
}
