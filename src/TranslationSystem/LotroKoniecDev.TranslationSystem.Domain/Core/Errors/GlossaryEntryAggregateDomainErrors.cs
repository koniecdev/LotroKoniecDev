using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Enums;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;

namespace LotroKoniecDev.TranslationSystem.Domain.Core.Errors;

public static partial class DomainErrors
{
    public static class GlossaryEntry
    {
        private const string EnglishTerm = "EnglishTerm";
        private const string PolishTerm = "PolishTerm";
        private const string Note = "Note";
        private const string OtherPolishForms = "OtherPolishForms";

        public static Error NotFound(GlossaryEntryId id)
            => HasNotBeenFound(nameof(GlossaryEntry), id.Value);

        public static Error AlreadyExists(string englishTerm, string polishTerm)
            => InvalidOperation(nameof(GlossaryEntry),
                $"The glossary already has '{englishTerm}' as '{polishTerm}'.",
                nameof(AlreadyExists));

        /// <summary>
        /// The form was opened before somebody else changed the entry (spec 0024).
        /// </summary>
        public static Error ChangedMeanwhile
            => new($"{nameof(GlossaryEntry)}.{nameof(ChangedMeanwhile)}",
                "Someone else changed the glossary entry since the form was opened.",
                TypeOfError.Conflict);

        public static class EnglishTermProperty
        {
            public static Error NullOrEmpty
                => Required(nameof(GlossaryEntry), EnglishTerm);

            public static Error LongerThanAllowed
                => TooManyCharacters(nameof(GlossaryEntry), EnglishTerm, GlossaryEnglishTerm.MaxLength);

            public static Error NoLetterOrDigit
                => WithoutAWord(EnglishTerm);
        }

        public static class PolishTermProperty
        {
            public static Error NullOrEmpty
                => Required(nameof(GlossaryEntry), PolishTerm);

            public static Error LongerThanAllowed
                => TooManyCharacters(nameof(GlossaryEntry), PolishTerm, GlossaryPolishTerm.MaxLength);

            public static Error NoLetterOrDigit
                => WithoutAWord(PolishTerm);
        }

        public static class NoteProperty
        {
            public static Error Blank
                => new($"{nameof(GlossaryEntry)}.{Note}.Blank",
                    "The note must not be blank. Leave it out when the entry has none.",
                    TypeOfError.Validation);

            public static Error LongerThanAllowed
                => TooManyCharacters(nameof(GlossaryEntry), Note, GlossaryNote.MaxLength);
        }

        public static class OtherPolishFormsProperty
        {
            public static Error TooMany
                => new($"{nameof(GlossaryEntry)}.{OtherPolishForms}.TooMany",
                    $"An entry can have at most {GlossaryOtherPolishForms.MaxForms} other Polish forms.",
                    TypeOfError.Validation);

            public static Error LongerThanAllowed
                => TooManyCharacters(nameof(GlossaryEntry), OtherPolishForms, GlossaryOtherPolishForms.FormMaxLength);

            public static Error NoLetterOrDigit
                => WithoutAWord(OtherPolishForms);
        }

        private static Error WithoutAWord(string property)
            => new($"{nameof(GlossaryEntry)}.{property}.NoLetterOrDigit",
                $"The {property.ToLowerInvariant()} must hold a letter or a digit.",
                TypeOfError.Validation);
    }
}
