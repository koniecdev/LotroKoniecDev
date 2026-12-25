using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CompanionDatasetAggregate.ValueObjects;

namespace LotroKoniecDev.TranslationSystem.Domain.Core.Errors;

public static partial class DomainErrors
{
    public static class CompanionDataset
    {
        private const string Label = "Label";

        public static class LabelProperty
        {
            public static Error NullOrEmpty
                => Required(nameof(CompanionDataset), Label);

            public static Error LongerThanAllowed
                => TooManyCharacters(nameof(CompanionDataset), Label, CompanionDatasetLabel.MaxLength);
        }
    }
}
