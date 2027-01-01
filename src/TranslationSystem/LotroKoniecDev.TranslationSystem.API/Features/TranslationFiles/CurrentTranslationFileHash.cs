using System.Collections.Concurrent;

namespace LotroKoniecDev.TranslationSystem.API.Features.TranslationFiles;

/// <summary>
/// The content hash of the newest translation file of each language, held in memory (#1941, ADR-0064).
/// Every start of the game asks for it, and the database sleeps after five quiet minutes, so the question
/// must not reach the database. The rebuild that saved a file sets its hash. Like the rebuild's gate, this
/// assumes one API process. A stored file changed by hand needs a restart of the API.
/// </summary>
internal sealed class CurrentTranslationFileHash
{
    private readonly ConcurrentDictionary<string, string> _hashes = new(StringComparer.Ordinal);

    public string? Find(string language) => _hashes.GetValueOrDefault(language);

    /// <summary>
    /// Only for the rebuild, right after its save.
    /// </summary>
    public void Set(string language, string contentHash) => _hashes[language] = contentHash;

    /// <summary>
    /// For a hash read from the database. It returns the hash that is held afterwards: a rebuild may have
    /// set a newer one since the read, and that one stays.
    /// </summary>
    public string HoldIfNone(string language, string contentHash) => _hashes.GetOrAdd(language, contentHash);

    /// <summary>
    /// For a download that found a newer file in the database than the hash it asked for. It changes nothing
    /// when a rebuild has set another hash in the meantime.
    /// </summary>
    public void ReplaceIfStillHeld(string language, string askedHash, string storedHash)
        => _hashes.TryUpdate(language, storedHash, askedHash);

    /// <summary>
    /// For the integration tests, which truncate the tables under a running host.
    /// </summary>
    internal void Clear() => _hashes.Clear();
}
