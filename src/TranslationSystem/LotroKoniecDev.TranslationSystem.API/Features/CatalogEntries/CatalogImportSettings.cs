using LotroKoniecDev.TranslationSystem.Contracts.Import;

namespace LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;

internal sealed class CatalogImportSettings
{
    public const string ConfigurationSection = "CatalogImport";

    /// <summary>
    /// In bytes, for both the request body and the multipart form. A zip of LOTRO Companion's whole data
    /// repository has 110 MB, and an admin may send it as it is.
    /// </summary>
    public long MaxUploadBytes { get; init; } = ImportUploadLimits.MaxUploadBytes;

    /// <summary>
    /// In bytes, for the unpacked size of the files we read together (41 MB in 2026). A small zip can unpack to
    /// many gigabytes. It does not bound the memory exactly: a file of tiny records takes about seven times its
    /// size, because every entry stays in memory until the import ends.
    /// </summary>
    public long MaxUnpackedBytes { get; init; } = 128L * 1024 * 1024;
}
