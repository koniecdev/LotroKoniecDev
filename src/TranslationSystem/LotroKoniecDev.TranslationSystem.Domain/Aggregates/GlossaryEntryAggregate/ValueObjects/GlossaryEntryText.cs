using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.ValueObjects;

/// <summary>
/// Everything a person writes in a glossary entry. The history keeps it before and after each change.
/// </summary>
public sealed class GlossaryEntryText : ValueObject
{
    public GlossaryEnglishTerm EnglishTerm { get; }
    public GlossaryPolishTerm PolishTerm { get; }
    public GlossaryNote? Note { get; }
    public GlossaryOtherPolishForms OtherPolishForms { get; }

    /// <summary>
    /// False for a term that is also an everyday word, because the editor would warn about right texts.
    /// </summary>
    public bool WarnsWhenMissing { get; }

    /// <summary>
    /// A blank note is no note, because a form always sends the field.
    /// </summary>
    public static Result<GlossaryEntryText> Create(
        string englishTerm,
        string polishTerm,
        string? note,
        IEnumerable<string> otherPolishForms,
        bool warnsWhenMissing)
    {
        Result<GlossaryEnglishTerm> englishTermResult = GlossaryEnglishTerm.Create(englishTerm);
        if (englishTermResult.IsFailure)
        {
            return Result.Failure<GlossaryEntryText>(englishTermResult.Error);
        }

        Result<GlossaryPolishTerm> polishTermResult = GlossaryPolishTerm.Create(polishTerm);
        if (polishTermResult.IsFailure)
        {
            return Result.Failure<GlossaryEntryText>(polishTermResult.Error);
        }

        GlossaryNote? noteValue = null;
        note = UnsupportedCharacters.RemoveFrom(note);
        if (!string.IsNullOrWhiteSpace(note))
        {
            Result<GlossaryNote> noteResult = GlossaryNote.Create(note);
            if (noteResult.IsFailure)
            {
                return Result.Failure<GlossaryEntryText>(noteResult.Error);
            }

            noteValue = noteResult.Value;
        }

        Result<GlossaryOtherPolishForms> otherPolishFormsResult = GlossaryOtherPolishForms.Create(otherPolishForms);
        if (otherPolishFormsResult.IsFailure)
        {
            return Result.Failure<GlossaryEntryText>(otherPolishFormsResult.Error);
        }

        GlossaryEntryText instance = new(
            englishTermResult.Value,
            polishTermResult.Value,
            noteValue,
            otherPolishFormsResult.Value,
            warnsWhenMissing);

        return Result.Success(instance);
    }

    internal GlossaryEntryText(
        GlossaryEnglishTerm englishTerm,
        GlossaryPolishTerm polishTerm,
        GlossaryNote? note,
        GlossaryOtherPolishForms otherPolishForms,
        bool warnsWhenMissing)
    {
        EnglishTerm = englishTerm;
        PolishTerm = polishTerm;
        Note = note;
        OtherPolishForms = otherPolishForms;
        WarnsWhenMissing = warnsWhenMissing;
    }

    private GlossaryEntryText()
    {
        EnglishTerm = null!;
        PolishTerm = null!;
        OtherPolishForms = null!;
    }

    protected override IEnumerable<object> GetAtomicValues()
    {
        yield return EnglishTerm;
        yield return PolishTerm;
        // A note is never blank, so an empty text stands for "no note" here.
        yield return Note?.Value ?? string.Empty;
        yield return OtherPolishForms;
        yield return WarnsWhenMissing;
    }
}
