using System.Text;

namespace LotroKoniecDev.Application.Features.ErrorReporting;

/// <summary>How much of the log a report holds (spec 0020). The log never rotates, so it can be large.</summary>
public static class DesktopLogTail
{
    public const int MaxLines = 200;

    public const int MaxBytes = 256 * 1024;

    /// <summary>
    /// Keeps the last <see cref="MaxLines"/> lines that fit into <see cref="MaxBytes"/> bytes of UTF-8. A line is
    /// kept whole or not at all: a path cut in the middle would hide a name from the scrubber.
    /// </summary>
    public static string Fit(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        int start = text.Length;
        int bytes = 0;
        for (int lines = 0; lines < MaxLines && start > 0; lines++)
        {
            // The character before the start is the break that closes this line, so the search skips it.
            int lineStart = start > 1 ? text.LastIndexOf('\n', start - 2) + 1 : 0;
            bytes += Encoding.UTF8.GetByteCount(text.AsSpan(lineStart, start - lineStart));
            if (bytes > MaxBytes)
            {
                break;
            }

            start = lineStart;
        }

        return text[start..];
    }
}
