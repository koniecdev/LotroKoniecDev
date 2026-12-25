using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Services;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.ValueObjects;

public sealed class CatalogEntryName : ValueObject
{
    public const int MaxLength = 256;

    public string Value { get; }

    public override string ToString() => Value;

    public static Result<CatalogEntryName> Create(string value)
    {
        value = UnsupportedCharacters.RemoveFrom(value);

        if (string.IsNullOrWhiteSpace(value))
        {
            return Result.Failure<CatalogEntryName>(DomainErrors.CatalogEntry.NameProperty.NullOrEmpty);
        }

        value = OneLineText.From(value);

        if (value.Length > MaxLength)
        {
            return Result.Failure<CatalogEntryName>(DomainErrors.CatalogEntry.NameProperty.LongerThanAllowed);
        }

        CatalogEntryName instance = new(value);

        return Result.Success(instance);
    }

    private CatalogEntryName(string value)
    {
        Value = value;
    }

    protected override IEnumerable<object> GetAtomicValues()
    {
        yield return Value;
    }
}
