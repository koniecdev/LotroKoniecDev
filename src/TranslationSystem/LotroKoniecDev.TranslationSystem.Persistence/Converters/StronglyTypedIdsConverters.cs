using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CompanionDatasetAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Projections;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace LotroKoniecDev.TranslationSystem.Persistence.Converters;

public static class StronglyTypedIdsConverters
{
    public static ModelConfigurationBuilder RegisterAllStronglyTypedIdConverters(
        this ModelConfigurationBuilder configurationBuilder)
    {
        // Npgsql's `timestamp with time zone` only accepts a DateTimeOffset with a UTC offset.
        // Convert on the way in, so no caller has to remember ToUniversalTime().
        configurationBuilder
            .Properties<DateTimeOffset>()
            .HaveConversion<UtcDateTimeOffsetConverter>();

        configurationBuilder
            .Properties<GameVersionId>()
            .HaveConversion<StronglyTypedIdValueConverter<GameVersionId>>();

        configurationBuilder
            .Properties<TranslationId>()
            .HaveConversion<StronglyTypedIdValueConverter<TranslationId>>();

        configurationBuilder
            .Properties<TranslationProposalId>()
            .HaveConversion<StronglyTypedIdValueConverter<TranslationProposalId>>();

        configurationBuilder
            .Properties<PrecomputedTranslationFileId>()
            .HaveConversion<StronglyTypedIdValueConverter<PrecomputedTranslationFileId>>();

        configurationBuilder
            .Properties<CatalogEntryId>()
            .HaveConversion<StronglyTypedIdValueConverter<CatalogEntryId>>();

        configurationBuilder
            .Properties<CatalogTextSlotId>()
            .HaveConversion<StronglyTypedIdValueConverter<CatalogTextSlotId>>();

        configurationBuilder
            .Properties<CompanionDatasetId>()
            .HaveConversion<StronglyTypedIdValueConverter<CompanionDatasetId>>();

        configurationBuilder
            .Properties<GlossaryEntryId>()
            .HaveConversion<StronglyTypedIdValueConverter<GlossaryEntryId>>();

        configurationBuilder
            .Properties<GlossaryChangeId>()
            .HaveConversion<StronglyTypedIdValueConverter<GlossaryChangeId>>();

        configurationBuilder
            .Properties<TranslatorId>()
            .HaveConversion<StronglyTypedIdValueConverter<TranslatorId>>();

        // The AuthSystem user id (ADR-0004). It lives in the SharedKernel, not the TMS Primitives.
        configurationBuilder
            .Properties<IdentityId>()
            .HaveConversion<StronglyTypedIdValueConverter<IdentityId>>();

        return configurationBuilder;
    }

    private sealed class UtcDateTimeOffsetConverter() : ValueConverter<DateTimeOffset, DateTimeOffset>(
        dto => dto.ToUniversalTime(),
        dto => dto.ToUniversalTime());
}
