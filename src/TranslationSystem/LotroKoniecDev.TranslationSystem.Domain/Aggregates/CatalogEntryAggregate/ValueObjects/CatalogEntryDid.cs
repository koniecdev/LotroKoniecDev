using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.ValueObjects;

/// <summary>
/// The game's own id number of a quest, a deed or an item (DID). Two kinds can share one, so it names
/// an entry only together with the kind, and it is never our key (ADR-0086).
/// </summary>
public sealed class CatalogEntryDid : ValueObject
{
    /// <summary>
    /// The accepted range ends at <see cref="int.MaxValue"/>, wider than the 0x70 band on purpose
    /// (ADR-0086).
    /// </summary>
    public const int MinValue = 0x70000000;

    public int Value { get; }

    public override string ToString() => $"{Value}";

    public static Result<CatalogEntryDid> Create(int value)
    {
        if (value < MinValue)
        {
            return Result.Failure<CatalogEntryDid>(DomainErrors.CatalogEntry.DidProperty.OutsideAllowedRange);
        }

        CatalogEntryDid instance = new(value);

        return Result.Success(instance);
    }

    private CatalogEntryDid(int value)
    {
        Value = value;
    }

    protected override IEnumerable<object> GetAtomicValues()
    {
        yield return Value;
    }
}
