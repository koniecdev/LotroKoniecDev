using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Enums;

namespace LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;

/// <summary>
/// <see cref="TypeOfError.DataConflict"/>, so the API answers 422 (spec 0008). Each one refuses the whole upload
/// before anything is written.
/// </summary>
internal static class CatalogImportErrors
{
    public static Error NotAZip
        => new("CatalogImport.NotAZip",
            "The upload is not a zip file, or the zip is damaged.",
            TypeOfError.DataConflict);

    public static Error NoKnownFile(IEnumerable<string> knownFiles)
        => new("CatalogImport.NoKnownFile",
            $"The zip has none of the files the import can read: {string.Join(", ", knownFiles)}.",
            TypeOfError.DataConflict);

    public static Error SameFileTwice(string file)
        => new("CatalogImport.SameFileTwice",
            $"The zip has {file} more than once, so it is not clear which one to read.",
            TypeOfError.DataConflict);

    /// <param name="missingFiles">Of every kind in the zip, so one answer names them all.</param>
    public static Error CategoryListMissing(IEnumerable<string> missingFiles)
        => new("CatalogImport.CategoryListMissing",
            $"The zip has no complete list of the category names. Missing files: {string.Join(", ", missingFiles)}.",
            TypeOfError.DataConflict);

    public static Error UnpackedTooLarge(long maxUnpackedBytes)
        => new("CatalogImport.UnpackedTooLarge",
            $"The files the import reads have more than {maxUnpackedBytes} bytes when they are unpacked.",
            TypeOfError.DataConflict);

    public static Error DamagedFile(string file)
        => new("CatalogImport.DamagedFile",
            $"The zip is damaged, or it uses a password or an unknown compression: {file} cannot be unpacked.",
            TypeOfError.DataConflict);

    // "At least", because the parser stops at its own cap.
    public static Error ParseFailed(int errorCount, IEnumerable<string> firstErrors)
        => new("CatalogImport.ParseFailed",
            $"The upload has at least {errorCount} error(s), so nothing was imported. The first ones:\n"
            + string.Join('\n', firstErrors),
            TypeOfError.DataConflict);

    /// <param name="reasons">Why the records were left out. None when the file has no records.</param>
    public static Error NoEntries(string file, IEnumerable<string> reasons)
        => new("CatalogImport.NoEntries",
            string.Join(
                '\n', reasons.Prepend($"{file} gives no entries, so the import would only delete the ones we have.")),
            TypeOfError.DataConflict);
}
