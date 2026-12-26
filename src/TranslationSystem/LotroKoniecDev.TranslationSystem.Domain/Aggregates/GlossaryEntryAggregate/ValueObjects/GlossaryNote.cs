using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Texts;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.ValueObjects;

/// <summary>
/// When to use the term, for example "the village, not the common word". An entry with no note has none.
/// </summary>
public sealed class GlossaryNote : ValueObject
{
    public const int MaxLength = 500;

    public string Value { get; }

    public override string ToString() => Value;

    public static Result<GlossaryNote> Create(string value)
    {
        value = UnsupportedCharacters.RemoveFrom(value);

        if (string.IsNullOrWhiteSpace(value))
        {
            return Result.Failure<GlossaryNote>(DomainErrors.GlossaryEntry.NoteProperty.Blank);
        }

        value = OneLineText.From(value);

        if (value.Length > MaxLength)
        {
            return Result.Failure<GlossaryNote>(DomainErrors.GlossaryEntry.NoteProperty.LongerThanAllowed);
        }

        GlossaryNote instance = new(value);

        return Result.Success(instance);
    }

    private GlossaryNote(string value)
    {
        Value = value;
    }

    protected override IEnumerable<object> GetAtomicValues()
    {
        yield return Value;
    }
}
