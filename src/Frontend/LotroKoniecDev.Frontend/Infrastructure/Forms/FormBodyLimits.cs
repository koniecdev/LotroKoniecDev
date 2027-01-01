namespace LotroKoniecDev.Frontend.Infrastructure.Forms;

/// <summary>
/// The site takes only what its forms need. The import page is the one exception
/// (<c>ImportUploadSizeMiddleware</c>).
/// </summary>
internal static class FormBodyLimits
{
    /// <summary>
    /// In bytes (1 MB). The editor's form sends two texts of up to 32767 characters, about 590 KB when a
    /// character takes nine bytes in the form's encoding. The glossary's upload takes a file of up to 512 KB. The
    /// send-back of a whole page is the biggest: 100 reasons of 1,000 characters, about 930 KB.
    /// </summary>
    internal const long MaxBytes = 1024 * 1024;
}
