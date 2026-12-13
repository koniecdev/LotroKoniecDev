namespace LotroKoniecDev.Application.Abstractions;

/// <summary>Reads the desktop app's own log while the app writes to it.</summary>
public interface IDesktopLogReader
{
    /// <summary>The folder the player can open to see the log.</summary>
    string LogFolder { get; }

    /// <returns>The length of the log now, in bytes, or 0 when it cannot be read.</returns>
    long ReadLength();

    /// <summary>The last lines of the log's first <paramref name="length"/> bytes, within the limits of a report.</summary>
    /// <returns>An empty text when the log cannot be read, or is now shorter: then it is not the same file.</returns>
    string ReadTail(long length);
}
