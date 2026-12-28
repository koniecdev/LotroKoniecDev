using LotroKoniecDev.Frontend.Components.Pages.Editor;
using LotroKoniecDev.TranslationSystem.Contracts.Glossary;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Editor;

public sealed class TranslationWarningsTests
{
    [Fact]
    public void For_ATermWithACharacterTheSaveDrops_ShouldNotSayThatTheTermIsMissing()
    {
        // Arrange: the save stores „Szeryf”, without the invisible character in the middle.
        TranslationDetailResponse row = new(
            TranslationId.Create(), 620756992, 1, "The Shirriff waits.", null, null, null, null, null, null,
            TranslationStatus.Untranslated, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch)
        {
            GlossaryTerms = [new GlossaryTermResponse(GlossaryEntryId.Create(), "Shirriff", "Szeryf", null, [], WarnsWhenMissing: true)]
        };

        // Act
        IReadOnlyList<TranslationSlip> warnings = TranslationWarnings.For(row, "Sze\u0002ryf czeka.");

        // Assert
        warnings.ShouldNotContain(warning => warning.Kind == TranslationSlipKind.GlossaryTerm);
    }
}
