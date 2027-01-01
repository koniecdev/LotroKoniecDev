using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Enums;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Constants;

namespace LotroKoniecDev.TranslationSystem.Domain.Core.Errors;

public static partial class DomainErrors
{
    public static class TranslationEntity
    {
        public static Error NotFound(TranslationId id)
            => HasNotBeenFound(nameof(TranslationEntity), id.Value);

        public static Error CannotEditRemoved
            => InvalidOperation(nameof(TranslationEntity),
                "A soft-removed translation cannot be edited.",
                "CannotEditRemoved");

        public static Error CannotEditNothingToTranslate
            => InvalidOperation(nameof(TranslationEntity),
                "This row has nothing to translate, so it takes no Polish text.",
                "CannotEditNothingToTranslate");

        public static Error CannotApproveWithoutTranslation
            => InvalidOperation(nameof(TranslationEntity),
                "A translation cannot be approved without Polish content.",
                "CannotApproveWithoutTranslation");

        public static Error CannotApproveRemoved
            => InvalidOperation(nameof(TranslationEntity),
                "A soft-removed translation cannot be approved.",
                "CannotApproveRemoved");

        public static Error CannotRejectRemoved
            => InvalidOperation(nameof(TranslationEntity),
                "A text of a soft-removed translation cannot be sent back.",
                "CannotRejectRemoved");

        /// <summary>
        /// The request named a proposal it may not take, or the row changed since the page was loaded
        /// (spec 0014, "Approve and reject name the proposal").
        /// </summary>
        public static Error StaleProposal
            => new($"{nameof(TranslationEntity)}.{nameof(StaleProposal)}",
                "The translation changed since the page was loaded, or the proposal is no longer one this request may take.",
                TypeOfError.Conflict);

        /// <summary>
        /// Another write decided the row's waiting proposal after this request read the row; the row's
        /// <c>xmin</c> would refuse the save anyway (spec 0014, INV-1.13).
        /// </summary>
        public static Error ChangedMeanwhile
            => new($"{nameof(TranslationEntity)}.{nameof(ChangedMeanwhile)}",
                "Someone else changed the translation at the same moment.",
                TypeOfError.Conflict);

        public static class FragmentKeyProperty
        {
            public static Error InvalidFileId
                => new($"{nameof(TranslationEntity)}.FileId.Invalid",
                    "The file id must be a positive number.",
                    TypeOfError.Validation);

            public static Error InvalidGossipId
                => new($"{nameof(TranslationEntity)}.GossipId.Invalid",
                    "The gossip id must not be negative.",
                    TypeOfError.Validation);
        }

        public static class TranslatedTextProperty
        {
            public static Error PlaceholderCountMismatch(int englishCount, int polishCount)
                => new($"{nameof(TranslationEntity)}.TranslatedText.PlaceholderCountMismatch",
                    $"The Polish text has {polishCount} placeholder(s) and the English has {englishCount}; "
                    + "they must match.",
                    TypeOfError.Validation);
        }
    }

    public static class TranslationProposalEntity
    {
        /// <summary>Nobody decides about their own text that was never live, the admin included (spec 0014).</summary>
        public static Error OwnProposal
            => new($"{nameof(TranslationProposal)}.{nameof(OwnProposal)}",
                "The caller wrote this text, so somebody else decides about it.",
                TypeOfError.Forbidden);

        public static class TextProperty
        {
            public static Error NullOrEmpty
                => Required(nameof(TranslationProposalEntity), nameof(TranslationProposal.Text));

            public static Error LongerThanAllowed
                => TooManyCharacters(
                    nameof(TranslationProposalEntity), nameof(TranslationProposal.Text), DatFormatConstants.MaxTranslatedTextLength);

            public static Error UnsupportedCharacter
                => new($"{nameof(TranslationProposalEntity)}.{nameof(TranslationProposal.Text)}.UnsupportedCharacter",
                    "The text holds a character that no text of the game uses.",
                    TypeOfError.Validation);
        }

        public static class RejectionReasonProperty
        {
            public static Error NullOrEmpty
                => Required(nameof(TranslationProposalEntity), nameof(TranslationProposal.RejectionReason));

            public static Error LongerThanAllowed
                => TooManyCharacters(
                    nameof(TranslationProposalEntity),
                    nameof(TranslationProposal.RejectionReason),
                    TranslationRejectionLimits.MaxReasonLength);
        }
    }
}
