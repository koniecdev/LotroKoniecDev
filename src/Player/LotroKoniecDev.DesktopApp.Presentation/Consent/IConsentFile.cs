namespace LotroKoniecDev.DesktopApp.Presentation.Consent;

/// <summary>
/// The app's <c>consent.json</c> (spec 0021). The exe gives the real file in its own <c>data</c> folder, so the UI
/// tests stay pure. Read, write and delete failures surface as <see cref="IOException"/> or
/// <see cref="UnauthorizedAccessException"/>.
/// </summary>
public interface IConsentFile
{
    bool Exists();

    string Read();

    /// <summary>Replaces the whole file at once, so a crash halfway never leaves half a file.</summary>
    void Write(string contents);

    /// <summary>A file or folder that is not there counts as deleted, as it reads as no answer.</summary>
    void Delete();
}
