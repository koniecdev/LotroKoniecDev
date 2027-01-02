using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.ValueObjects;

/// <summary>
/// What a text is for: a fixed list for quests and deeds, the name of the XML attribute for the other
/// kinds (ADR-0086 §7). Those kinds can also have <c>FoundName</c>, our word for a name that the import found.
/// </summary>
public sealed class CatalogTextRole : ValueObject
{
    public const int MaxLength = 50;

    public string Value { get; }

    public override string ToString() => Value;

    public static Result<CatalogTextRole> Create(string value)
    {
        value = UnsupportedCharacters.RemoveFrom(value);

        if (string.IsNullOrWhiteSpace(value))
        {
            return Result.Failure<CatalogTextRole>(DomainErrors.CatalogTextSlot.RoleProperty.NullOrEmpty);
        }

        value = value.Trim();

        if (value.Length > MaxLength)
        {
            return Result.Failure<CatalogTextRole>(DomainErrors.CatalogTextSlot.RoleProperty.LongerThanAllowed);
        }

        CatalogTextRole instance = new(value);

        return Result.Success(instance);
    }

    private CatalogTextRole(string value)
    {
        Value = value;
    }

    protected override IEnumerable<object> GetAtomicValues()
    {
        yield return Value;
    }
}
