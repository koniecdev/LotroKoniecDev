using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Texts;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.ValueObjects;

public sealed class GlossaryPolishTerm : ValueObject
{
    public const int MaxLength = 100;

    public string Value { get; }

    public override string ToString() => Value;

    public static Result<GlossaryPolishTerm> Create(string value)
    {
        value = UnsupportedCharacters.RemoveFrom(value);

        if (string.IsNullOrWhiteSpace(value))
        {
            return Result.Failure<GlossaryPolishTerm>(DomainErrors.GlossaryEntry.PolishTermProperty.NullOrEmpty);
        }

        value = OneLineText.From(value);

        if (value.Length > MaxLength)
        {
            return Result.Failure<GlossaryPolishTerm>(DomainErrors.GlossaryEntry.PolishTermProperty.LongerThanAllowed);
        }

        // The editor looks for the words of the term, so a term with no word could never be found.
        if (!GlossaryTermText.HasWord(value))
        {
            return Result.Failure<GlossaryPolishTerm>(DomainErrors.GlossaryEntry.PolishTermProperty.NoLetterOrDigit);
        }

        GlossaryPolishTerm instance = new(value);

        return Result.Success(instance);
    }

    private GlossaryPolishTerm(string value)
    {
        Value = value;
    }

    protected override IEnumerable<object> GetAtomicValues()
    {
        yield return Value;
    }
}
