using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Enums;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.ValueObjects;

namespace LotroKoniecDev.TranslationSystem.Domain.Core.Errors;

/// <remarks>
/// No <c>Entity</c> suffix here: the concept is never called "entity" (ADR-0086 §9). So <c>CatalogEntry</c>
/// means the error class in this file, and the property names are written out.
/// </remarks>
public static partial class DomainErrors
{
    public static class CatalogEntry
    {
        private const string Did = "Did";
        private const string Name = "Name";
        private const string Category = "Category";
        private const string TextSlots = "TextSlots";

        /// <param name="kind">Text from an address. It can be a kind this release does not know.</param>
        public static Error NotFound(string kind, int did)
            => new($"{nameof(CatalogEntry)}.NotFound",
                $"The catalog entry with kind: {kind} and DID: {did} has not been found.",
                TypeOfError.NotFound);

        public static class DidProperty
        {
            public static Error OutsideAllowedRange
                => new($"{nameof(CatalogEntry)}.{Did}.OutsideAllowedRange",
                    $"The DID must be a number from {CatalogEntryDid.MinValue} to {int.MaxValue}.",
                    TypeOfError.Validation);
        }

        public static class NameProperty
        {
            public static Error NullOrEmpty
                => Required(nameof(CatalogEntry), Name);

            public static Error LongerThanAllowed
                => TooManyCharacters(nameof(CatalogEntry), Name, CatalogEntryName.MaxLength);
        }

        public static class CategoryProperty
        {
            public static Error Blank
                => new($"{nameof(CatalogEntry)}.{Category}.Blank",
                    "The category must not be blank. Leave it out when the entry has none.",
                    TypeOfError.Validation);

            public static Error LongerThanAllowed
                => TooManyCharacters(nameof(CatalogEntry), Category, CatalogEntryCategory.MaxLength);
        }

        public static class TextSlotsProperty
        {
            public static Error Empty
                => new($"{nameof(CatalogEntry)}.{TextSlots}.Empty",
                    "A catalog entry must have at least one text. Leave out a record that has none.",
                    TypeOfError.Validation);
        }
    }

    public static class CatalogTextSlot
    {
        private const string Role = "Role";

        public static class RoleProperty
        {
            public static Error NullOrEmpty
                => Required(nameof(CatalogTextSlot), Role);

            public static Error LongerThanAllowed
                => TooManyCharacters(nameof(CatalogTextSlot), Role, CatalogTextRole.MaxLength);
        }
    }
}
