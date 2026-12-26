using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Texts;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.ValueObjects;

public sealed class GlossaryEnglishTerm : ValueObject
{
    public const int MaxLength = 100;

    public string Value { get; }

    public override string ToString() => Value;

    public static Result<GlossaryEnglishTerm> Create(string value)
    {
        value = UnsupportedCharacters.RemoveFrom(value);

        if (string.IsNullOrWhiteSpace(value))
        {
            return Result.Failure<GlossaryEnglishTerm>(DomainErrors.GlossaryEntry.EnglishTermProperty.NullOrEmpty);
        }

        value = OneLineText.From(value);

        if (value.Length > MaxLength)
        {
            return Result.Failure<GlossaryEnglishTerm>(DomainErrors.GlossaryEntry.EnglishTermProperty.LongerThanAllowed);
        }

        // A term such as "…" alone would be found in every text.
        if (!GlossaryTermText.HasWord(GlossaryTermText.LiteralOf(value)))
        {
            return Result.Failure<GlossaryEnglishTerm>(DomainErrors.GlossaryEntry.EnglishTermProperty.NoLetterOrDigit);
        }

        GlossaryEnglishTerm instance = new(value);

        return Result.Success(instance);
    }

    private GlossaryEnglishTerm(string value)
    {
        Value = value;
    }

    protected override IEnumerable<object> GetAtomicValues()
    {
        yield return Value;
    }
}
