using LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Features.CatalogEntries;

public sealed class CatalogImportSettingsTests
{
    [Fact]
    public void Defaults_ShouldTakeTheWholeCompanionRepositoryAndNotMuchMore()
    {
        // Act
        CatalogImportSettings settings = new();

        // Assert: the zip has 110 MB, and the files we read have 113 MB with the items (Update 50.3).
        settings.MaxUploadBytes.ShouldBe(256L * 1024 * 1024);
        settings.MaxUnpackedBytes.ShouldBe(128L * 1024 * 1024);
    }
}
