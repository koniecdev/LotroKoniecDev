using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Enums;
using LotroKoniecDev.TranslationSystem.Domain.Catalog.ValueObjects;

namespace LotroKoniecDev.TranslationSystem.Domain.Core.Errors;

/// <remarks>
/// No <c>Entity</c> suffix here: the catalog is imported reference data, not a domain model (spec 0008).
/// The Domain cannot see the catalog's persistence models, so the property names are written out and
/// the caller passes a maximum length that lives there (ADR-0086).
/// </remarks>
public static partial class DomainErrors
{
    public static class CatalogEntry
    {
        private const string Did = "Did";
        private const string Kind = "Kind";
        private const string Name = "Name";
        private const string Category = "Category";

        public static class DidProperty
        {
            public static Error OutsideAllowedRange
                => new($"{nameof(CatalogEntry)}.{Did}.OutsideAllowedRange",
                    $"The DID must be a number from {CatalogEntryDid.MinValue} to {int.MaxValue}.",
                    TypeOfError.Validation);
        }

        public static class KindProperty
        {
            public static Error NullOrEmpty
                => Required(nameof(CatalogEntry), Kind);

            public static Error LongerThanAllowed
                => TooManyCharacters(nameof(CatalogEntry), Kind, CatalogKind.MaxLength);

            public static Error InvalidFormat
                => new($"{nameof(CatalogEntry)}.{Kind}.InvalidFormat",
                    "The kind may hold only the letters A-Z and a-z and the digits 0-9.",
                    TypeOfError.Validation);
        }

        public static class NameProperty
        {
            public static Error NullOrEmpty
                => Required(nameof(CatalogEntry), Name);

            public static Error LongerThanAllowed(int maxLength)
                => TooManyCharacters(nameof(CatalogEntry), Name, maxLength);
        }

        public static class CategoryProperty
        {
            public static Error Blank
                => new($"{nameof(CatalogEntry)}.{Category}.Blank",
                    "The category must not be blank. Leave it out when the entry has none.",
                    TypeOfError.Validation);

            public static Error LongerThanAllowed(int maxLength)
                => TooManyCharacters(nameof(CatalogEntry), Category, maxLength);
        }
    }

    public static class CatalogTextSlot
    {
        private const string Role = "Role";

        public static class RoleProperty
        {
            public static Error NullOrEmpty
                => Required(nameof(CatalogTextSlot), Role);

            public static Error LongerThanAllowed(int maxLength)
                => TooManyCharacters(nameof(CatalogTextSlot), Role, maxLength);
        }
    }

    public static class CompanionDataset
    {
        private const string Label = "Label";

        public static class LabelProperty
        {
            public static Error NullOrEmpty
                => Required(nameof(CompanionDataset), Label);

            public static Error LongerThanAllowed(int maxLength)
                => TooManyCharacters(nameof(CompanionDataset), Label, maxLength);
        }
    }
}
