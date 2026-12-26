using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Texts;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.ValueObjects;

/// <summary>
/// Other Polish that is right for the term, such as the feminine form of a job name or a case that the
/// editor's check cannot work out (owner decision of 2026-12-23, #1369). One form per line; empty text means
/// none.
/// </summary>
public sealed class GlossaryOtherPolishForms : ValueObject
{
    public const int MaxForms = 20;
    public const int FormMaxLength = 100;
    public const int MaxLength = MaxForms * FormMaxLength + MaxForms - 1;

    private const char Separator = '\n';

    public string Value { get; }

    public IReadOnlyList<string> Forms => SplitForms(Value);

    public override string ToString() => Value;

    /// <summary>
    /// The one way back from the stored text to the forms, for the read side too.
    /// </summary>
    public static IReadOnlyList<string> SplitForms(string value) =>
        value.Split(Separator, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// A form that is there twice counts once.
    /// </summary>
    public static Result<GlossaryOtherPolishForms> Create(IEnumerable<string> forms)
    {
        ArgumentNullException.ThrowIfNull(forms);

        // One form over the limit is enough to refuse the list, however long it is.
        List<string> cleaned =
        [
            .. forms
                .Select(form => OneLineText.From(UnsupportedCharacters.RemoveFrom(form)))
                .Distinct(StringComparer.Ordinal)
                .Take(MaxForms + 1)
        ];

        if (cleaned.Count > MaxForms)
        {
            return Result.Failure<GlossaryOtherPolishForms>(DomainErrors.GlossaryEntry.OtherPolishFormsProperty.TooMany);
        }

        if (cleaned.Any(form => form.Length > FormMaxLength))
        {
            return Result.Failure<GlossaryOtherPolishForms>(
                DomainErrors.GlossaryEntry.OtherPolishFormsProperty.LongerThanAllowed);
        }

        if (!cleaned.All(GlossaryTermText.HasWord))
        {
            return Result.Failure<GlossaryOtherPolishForms>(
                DomainErrors.GlossaryEntry.OtherPolishFormsProperty.NoLetterOrDigit);
        }

        GlossaryOtherPolishForms instance = new(string.Join(Separator, cleaned));

        return Result.Success(instance);
    }

    private GlossaryOtherPolishForms(string value)
    {
        Value = value;
    }

    protected override IEnumerable<object> GetAtomicValues()
    {
        yield return Value;
    }
}
