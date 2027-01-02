using LotroKoniecDev.TranslationSystem.API.Parsing.Companion;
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
    /// In bytes, for the unpacked size of the files we read together (113 MB in 2026, 73 MB of them the items). A
    /// small zip can unpack to many gigabytes. The memory that the entries take is bounded by
    /// <see cref="CompanionFileParser.MaxRows"/>.
    /// </summary>
    public long MaxUnpackedBytes { get; init; } = 128L * 1024 * 1024;
}
