using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Constants;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;

/// <summary>
/// The Polish text of a proposal, as stored: after the trailing line break rule of #1476, raw, never
/// escaped (ADR-0039). The DAT limits its length, and <see cref="Create"/> refuses a text with one of the
/// <see cref="UnsupportedCharacters"/> (ADR-0043).
/// </summary>
public sealed class TranslationProposalText : ValueObject
{
    public string Value { get; }

    public override string ToString() => Value;

    public static Result<TranslationProposalText> Create(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Result.Failure<TranslationProposalText>(DomainErrors.TranslationProposalEntity.TextProperty.NullOrEmpty);
        }

        if (value.Length > DatFormatConstants.MaxTranslatedTextLength)
        {
            return Result.Failure<TranslationProposalText>(DomainErrors.TranslationProposalEntity.TextProperty.LongerThanAllowed);
        }

        if (UnsupportedCharacters.AreIn(value))
        {
            return Result.Failure<TranslationProposalText>(DomainErrors.TranslationProposalEntity.TextProperty.UnsupportedCharacter);
        }

        TranslationProposalText instance = new(value);

        return Result.Success(instance);
    }

    private TranslationProposalText(string value)
    {
        Value = value;
    }

    protected override IEnumerable<object> GetAtomicValues()
    {
        yield return Value;
    }
}
