using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;

namespace LotroKoniecDev.TranslationSystem.Domain.Catalog.ValueObjects;

/// <summary>
/// What a catalog entry is, such as <c>Quest</c> or <c>Item</c>. Text instead of an enum, because the
/// list of kinds grows with the Companion files we read (spec 0008).
/// </summary>
public sealed class CatalogKind : ValueObject
{
    public const int MaxLength = 50;

    public string Value { get; }

    public override string ToString() => Value;

    public static Result<CatalogKind> Create(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Result.Failure<CatalogKind>(DomainErrors.CatalogEntry.KindProperty.NullOrEmpty);
        }

        value = value.Trim();

        if (value.Length > MaxLength)
        {
            return Result.Failure<CatalogKind>(DomainErrors.CatalogEntry.KindProperty.LongerThanAllowed);
        }

        if (!value.All(char.IsAsciiLetterOrDigit))
        {
            return Result.Failure<CatalogKind>(DomainErrors.CatalogEntry.KindProperty.InvalidFormat);
        }

        // The Companion files write their names in camelCase (privateEncounter).
        CatalogKind instance = new(char.ToUpperInvariant(value[0]) + value[1..]);

        return Result.Success(instance);
    }

    private CatalogKind(string value)
    {
        Value = value;
    }

    protected override IEnumerable<object> GetAtomicValues()
    {
        yield return Value;
    }
}
