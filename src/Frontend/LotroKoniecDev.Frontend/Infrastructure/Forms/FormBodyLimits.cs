namespace LotroKoniecDev.Frontend.Infrastructure.Forms;

/// <summary>
/// The site takes only what its forms need. The import page is the one exception
/// (<c>ImportUploadSizeMiddleware</c>).
/// </summary>
internal static class FormBodyLimits
{
    /// <summary>
    /// In bytes (1 MB). The editor's form sends two texts of up to 32767 characters, about 590 KB when a
    /// character takes nine bytes in the form's encoding. The form in a row of the list sends one such text
    /// and the row's English, which is under 6000 characters today.
    /// </summary>
    internal const long MaxBytes = 1024 * 1024;
}
