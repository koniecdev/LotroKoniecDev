namespace LotroKoniecDev.Application.Features.TranslationFileSyncing;

/// <summary>What the launch sync did with the local translation file.</summary>
public enum TranslationFileSyncOutcome
{
    /// <summary>A newer file was downloaded and written to disk.</summary>
    Updated,

    /// <summary>The server said the cached file is current (HTTP 304), so nothing was downloaded.</summary>
    UpToDate,

    /// <summary>
    /// The server could not be reached, went silent, or took longer than the download may (#1381). The
    /// launch goes on with the local translation file.
    /// </summary>
    OfflineUsedCache,

    /// <summary>
    /// The downloaded file did not match the server's content hash, so it was refused. The launch goes
    /// on with the local translation file.
    /// </summary>
    IntegrityCheckFailedUsedCache,

    /// <summary>
    /// The file on the server is over this version's size limit, so it was not read to its end. The launch
    /// goes on with the local translation file (#1381).
    /// </summary>
    ResponseTooLargeUsedCache,

    /// <summary>
    /// The download endpoint could not be resolved: the service document did not offer it, its href
    /// was refused, or discovery failed with no usable cached endpoint. Nothing was fetched; we never
    /// guess a path (#611). The launch goes on with the local translation file, and when there is none
    /// the launch path reports the missing file and exits 2.
    /// </summary>
    EndpointUnresolvedUsedCache
}

/// <summary>The result of a translation-file sync, with a short text the CLI can print.</summary>
public sealed record TranslationFileSyncResponse(TranslationFileSyncOutcome Outcome, string? Detail)
{
    public override string ToString() => Outcome switch
    {
        TranslationFileSyncOutcome.Updated => "Downloaded the latest translation file from the server.",
        TranslationFileSyncOutcome.UpToDate => "Translation file is already up to date.",
        TranslationFileSyncOutcome.OfflineUsedCache =>
            $"Could not reach the translation server; continuing with the local translation file. {Detail}".TrimEnd(),
        TranslationFileSyncOutcome.IntegrityCheckFailedUsedCache =>
            $"The downloaded translation file failed the integrity check and was rejected; continuing with the local translation file. {Detail}".TrimEnd(),
        TranslationFileSyncOutcome.ResponseTooLargeUsedCache =>
            $"The translation file on the server is too large for this version; continuing with the local translation file. {Detail}".TrimEnd(),
        TranslationFileSyncOutcome.EndpointUnresolvedUsedCache =>
            $"Could not work out where to download the translation file from; continuing with the local translation file. {Detail}".TrimEnd(),
        _ => Outcome.ToString()
    };
}
