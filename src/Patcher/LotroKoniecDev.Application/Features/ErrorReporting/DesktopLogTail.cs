using System.Text;

namespace LotroKoniecDev.Application.Features.ErrorReporting;

/// <summary>How much of the log a report holds (spec 0020). The log never rotates, so it can be large.</summary>
public static class DesktopLogTail
{
    public const int MaxLines = 200;

    public const int MaxBytes = 256 * 1024;

    /// <summary>Keeps the last <see cref="MaxLines"/> lines, and of those the last <see cref="MaxBytes"/> bytes in UTF-8.</summary>
    public static string Fit(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        string lines = text[StartOfLastLines(text)..];
        if (Encoding.UTF8.GetByteCount(lines) <= MaxBytes)
        {
            return lines;
        }

        int start = lines.Length;
        int bytes = 0;
        while (start > 0)
        {
            int length = start > 1 && char.IsSurrogatePair(lines[start - 2], lines[start - 1]) ? 2 : 1;
            bytes += Encoding.UTF8.GetByteCount(lines.AsSpan(start - length, length));
            if (bytes > MaxBytes)
            {
                break;
            }

            start -= length;
        }

        return lines[start..];
    }

    private static int StartOfLastLines(string text)
    {
        // The line break at the very end closes the last line and starts no new one.
        int index = text.EndsWith('\n') ? text.Length - 1 : text.Length;
        for (int lines = 0; lines < MaxLines; lines++)
        {
            index = index == 0 ? -1 : text.LastIndexOf('\n', index - 1);
            if (index < 0)
            {
                return 0;
            }
        }

        return index + 1;
    }
}
