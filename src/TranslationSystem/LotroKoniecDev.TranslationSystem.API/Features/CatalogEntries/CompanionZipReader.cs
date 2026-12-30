using System.IO.Compression;
using System.IO.Hashing;
using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.API.Parsing.Companion;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;

namespace LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;

/// <summary>
/// Reads the LOTRO Companion files of one uploaded zip (spec 0008). It takes the files it knows by name, from any
/// folder, and unpacks nothing to disk, so a path in the zip is never used as a path.
/// </summary>
internal static class CompanionZipReader
{
    internal const int MaxShownErrors = 10;
    internal const int MaxShownErrorLength = 300;

    /// <summary>
    /// Companion puts translated copies there with the same file names, such as <c>labels/de/quests.xml</c>.
    /// </summary>
    private const string LabelsFolder = "labels";

    public static async Task<Result<CompanionUpload>> ReadAsync(
        Stream zip,
        long maxUnpackedBytes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(zip);

        ZipArchive? archive = null;
        try
        {
            archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true);

            // The list of files is read here, not in the constructor.
            _ = archive.Entries;
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentOutOfRangeException)
        {
            // The second one comes from the stream of an uploaded file, when the zip reader looks for something
            // before its start. A file shorter than the smallest zip does that.
            archive?.Dispose();
            return Result.Failure<CompanionUpload>(CatalogImportErrors.NotAZip);
        }

        using (archive)
        {
            Result<List<KindFiles>> filesResult = FindFiles(archive.Entries, maxUnpackedBytes);

            return filesResult.IsFailure
                ? Result.Failure<CompanionUpload>(filesResult.Error)
                : await ReadKindsAsync(filesResult.Value, cancellationToken);
        }
    }

    private static Result<List<KindFiles>> FindFiles(IReadOnlyCollection<ZipArchiveEntry> entries, long maxUnpackedBytes)
    {
        List<KindFiles> kinds = [];

        foreach (ICompanionRecordMap recordMap in CompanionRecordMaps.All)
        {
            string listPath = CompanionCategoryListReader.ListPathOf(recordMap.CategoryListName);
            string labelsPath = CompanionCategoryListReader.LabelsPathOf(recordMap.CategoryListName);

            ZipArchiveEntry[] data = [.. entries.Where(entry => IsDataFile(entry, recordMap.FileName))];
            if (data.Length is 0)
            {
                continue;
            }

            ZipArchiveEntry[] lists = [.. entries.Where(entry => EndsWithPath(entry, listPath))];
            ZipArchiveEntry[] labels = [.. entries.Where(entry => EndsWithPath(entry, labelsPath))];

            string? repeatedFile =
                data.Length > 1 ? recordMap.FileName
                : lists.Length > 1 ? listPath
                : labels.Length > 1 ? labelsPath
                : null;
            if (repeatedFile is not null)
            {
                return Result.Failure<List<KindFiles>>(CatalogImportErrors.SameFileTwice(repeatedFile));
            }

            kinds.Add(new KindFiles(recordMap, data[0], lists.SingleOrDefault(), labels.SingleOrDefault()));
        }

        if (kinds.Count is 0)
        {
            return Result.Failure<List<KindFiles>>(
                CatalogImportErrors.NoKnownFile(CompanionRecordMaps.All.Select(recordMap => recordMap.FileName)));
        }

        return FitsUnpacked(kinds, maxUnpackedBytes)
            ? Result.Success(kinds)
            : Result.Failure<List<KindFiles>>(CatalogImportErrors.UnpackedTooLarge(maxUnpackedBytes));
    }

    private static async Task<Result<CompanionUpload>> ReadKindsAsync(
        IReadOnlyList<KindFiles> kinds,
        CancellationToken cancellationToken)
    {
        List<CompanionCategoryList> categoryLists = [];
        List<CompanionKindUpload> uploads = [];
        List<string> errors = [];
        List<CatalogImportWarning> warnings = [];
        Error? noEntries = null;

        // First, because an entry gets its category when it is built. An error here does not stop the data files,
        // so one answer names the errors of every file.
        foreach (KindFiles kind in kinds)
        {
            if (kind.List is null || kind.Labels is null)
            {
                warnings.Add(DescribeMissingList(kind));
                continue;
            }

            string listName = kind.RecordMap.CategoryListName;
            CompanionCategoryListResult listResult;
            try
            {
                await using Stream list = await OpenCheckedAsync(kind.List, cancellationToken);
                await using Stream labels = await OpenCheckedAsync(kind.Labels, cancellationToken);
                listResult = await CompanionCategoryListReader.ReadAsync(listName, list, labels, cancellationToken);
            }
            catch (InvalidDataException)
            {
                return Result.Failure<CompanionUpload>(CatalogImportErrors.DamagedFile(
                    $"{CompanionCategoryListReader.ListPathOf(listName)} or {CompanionCategoryListReader.LabelsPathOf(listName)}"));
            }

            if (listResult.IsRejected)
            {
                // The message of a category list already names its file.
                errors.AddRange(listResult.Errors.Select(error => Describe(error, error.Message)));
                continue;
            }

            categoryLists.Add(listResult.List);
        }

        foreach (KindFiles kind in kinds)
        {
            string file = kind.RecordMap.FileName;
            CompanionParseResult parseResult;
            try
            {
                await using Stream data = await OpenCheckedAsync(kind.Data, cancellationToken);
                parseResult = await CompanionFileParser.ParseAsync(data, kind.RecordMap, categoryLists, cancellationToken);
            }
            catch (InvalidDataException)
            {
                return Result.Failure<CompanionUpload>(CatalogImportErrors.DamagedFile(file));
            }

            errors.AddRange(parseResult.Errors.Select(error => Describe(error, $"{file}: {error.Message}")));
            CatalogImportWarning[] fileWarnings = [.. parseResult.Warnings.Select(warning => Describe(warning, file))];
            warnings.AddRange(fileWarnings);

            // The domain refuses a kind with no entries too, but with an exception (ADR-0086 §5).
            if (parseResult.Entries.Count is 0)
            {
                noEntries ??= CatalogImportErrors.NoEntries(
                    file, fileWarnings.Take(MaxShownErrors).Select(warning => warning.Message));
            }

            uploads.Add(new CompanionKindUpload(
                kind.RecordMap.Kind, parseResult.Entries, parseResult.Entries.Sum(entry => entry.TextSlots.Count)));
        }

        if (errors.Count > 0)
        {
            return Result.Failure<CompanionUpload>(
                CatalogImportErrors.ParseFailed(errors.Count, errors.Take(MaxShownErrors)));
        }

        return noEntries is null
            ? Result.Success(new CompanionUpload(uploads, warnings))
            : Result.Failure<CompanionUpload>(noEntries);
    }

    /// <summary>
    /// .NET opens a stored file with a password as if it had none, and it does not compare the checksum. So a
    /// damaged file could pass as a good one with wrong text keys. This unpacks the file once more, for 41 MB in a
    /// fraction of a second.
    /// </summary>
    private static async Task<Stream> OpenCheckedAsync(ZipArchiveEntry file, CancellationToken cancellationToken)
    {
        if (file.IsEncrypted)
        {
            throw new InvalidDataException("The file has a password.");
        }

        Crc32 checksum = new();
        await using (Stream content = await file.OpenAsync(cancellationToken))
        {
            await checksum.AppendAsync(content, cancellationToken);
        }

        return checksum.GetCurrentHashAsUInt32() == file.Crc32
            ? await file.OpenAsync(cancellationToken)
            : throw new InvalidDataException("The checksum of the file is wrong.");
    }

    /// <summary>
    /// A packed file never unpacks to more than the size it declares, but a stored one can: it gives all of its
    /// packed bytes. Subtracting instead of adding, because the sizes of a forged zip can overflow a sum.
    /// </summary>
    private static bool FitsUnpacked(IReadOnlyList<KindFiles> kinds, long maxUnpackedBytes)
    {
        long bytesLeft = maxUnpackedBytes;

        foreach (ZipArchiveEntry file in kinds.SelectMany(kind => kind.All))
        {
            long unpackedBytes = Math.Max(file.Length, file.CompressedLength);
            if (unpackedBytes > bytesLeft)
            {
                return false;
            }

            bytesLeft -= unpackedBytes;
        }

        return true;
    }

    private static bool IsDataFile(ZipArchiveEntry entry, string fileName)
    {
        string[] parts = PathOf(entry).Split('/');

        return IsSameName(parts[^1], fileName) && !parts[..^1].Any(folder => IsSameName(folder, LabelsFolder));
    }

    private static bool EndsWithPath(ZipArchiveEntry entry, string path) =>
        $"/{PathOf(entry)}".EndsWith($"/{path}", StringComparison.OrdinalIgnoreCase);

    private static bool IsSameName(string name, string other) =>
        string.Equals(name, other, StringComparison.OrdinalIgnoreCase);

    // Some programs on Windows write a backslash.
    private static string PathOf(ZipArchiveEntry entry) => entry.FullName.Replace('\\', '/');

    private static CatalogImportWarning DescribeMissingList(KindFiles kind)
    {
        string listName = kind.RecordMap.CategoryListName;
        List<string> missingFiles = [];

        if (kind.List is null)
        {
            missingFiles.Add(CompanionCategoryListReader.ListPathOf(listName));
        }

        if (kind.Labels is null)
        {
            missingFiles.Add(CompanionCategoryListReader.LabelsPathOf(listName));
        }

        return new CatalogImportWarning(
            CatalogImportWarningCodes.CategoryListMissing,
            $"{kind.RecordMap.FileName}: The categories keep their numbers, because the zip has no "
            + $"{string.Join(" and no ", missingFiles)}.",
            kind.RecordMap.FileName,
            Count: null,
            FirstDid: null,
            missingFiles);
    }

    private static CatalogImportWarning Describe(CompanionParseWarning warning, string file) =>
        new(warning.Code,
            $"{file}: {warning.Message} Count: {warning.Count}, first id: {warning.FirstDid}.",
            file,
            warning.Count,
            warning.FirstDid,
            warning.UnknownPlace is { } place ? [place] : []);

    // The place stands behind the cut, so a long message never hides it.
    private static string Describe(CompanionParseError error, string message)
    {
        string place = error.Did is { } did ? $"line {error.LineNumber}, id {did}" : $"line {error.LineNumber}";

        return $"{CompanionMessageText.Shorten(message, MaxShownErrorLength)} ({place})";
    }

    /// <summary>
    /// The files of one kind in the zip. The upload may come without the two files of the category list.
    /// </summary>
    private sealed record KindFiles(
        ICompanionRecordMap RecordMap,
        ZipArchiveEntry Data,
        ZipArchiveEntry? List,
        ZipArchiveEntry? Labels)
    {
        public IEnumerable<ZipArchiveEntry> All => new[] { Data, List, Labels }.OfType<ZipArchiveEntry>();
    }
}
