using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationProposalAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Primitives.Constants;

namespace LotroKoniecDev.TranslationSystem.Domain.Core.Errors;

public static partial class DomainErrors
{
    public static class TranslationProposalEntity
    {
        public static class TextProperty
        {
            public static Error NullOrEmpty
                => Required(nameof(TranslationProposalEntity), nameof(TranslationProposal.Text));

            public static Error LongerThanAllowed
                => TooManyCharacters(
                    nameof(TranslationProposalEntity), nameof(TranslationProposal.Text), DatFormatConstants.MaxTranslatedTextLength);
        }
    }
}
