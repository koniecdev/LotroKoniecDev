using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Constants;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;

/// <summary>Why a reviewer sent a text back (spec 0014). Its author reads it in the editor.</summary>
public sealed class TranslationRejectionReason : ValueObject
{
    public string Value { get; }

    public override string ToString() => Value;

    public static Result<TranslationRejectionReason> Create(string? value)
    {
        string reason = TranslationRejectionReasonText.Clean(value);

        if (reason.Length is 0)
        {
            return Result.Failure<TranslationRejectionReason>(
                DomainErrors.TranslationProposalEntity.RejectionReasonProperty.NullOrEmpty);
        }

        if (reason.Length > TranslationRejectionLimits.MaxReasonLength)
        {
            return Result.Failure<TranslationRejectionReason>(
                DomainErrors.TranslationProposalEntity.RejectionReasonProperty.LongerThanAllowed);
        }

        TranslationRejectionReason instance = new(reason);

        return Result.Success(instance);
    }

    private TranslationRejectionReason(string value)
    {
        Value = value;
    }

    protected override IEnumerable<object> GetAtomicValues()
    {
        yield return Value;
    }
}
