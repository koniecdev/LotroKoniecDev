using LotroKoniecDev.DesktopApp.Presentation.Consent;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Shared;

/// <summary><c>consent.json</c> in memory. Set a failure to make the next read, write or delete throw like the disk would.</summary>
internal sealed class InMemoryConsentFile : IConsentFile
{
    public string? Contents { get; set; }

    public Exception? ReadFailure { get; set; }

    public Exception? WriteFailure { get; set; }

    public Exception? DeleteFailure { get; set; }

    public int WriteCount { get; private set; }

    public bool Exists() => Contents is not null;

    public string Read()
    {
        if (ReadFailure is not null)
        {
            throw ReadFailure;
        }

        return Contents ?? throw new FileNotFoundException("No consent file in memory.");
    }

    public void Write(string contents)
    {
        if (WriteFailure is not null)
        {
            throw WriteFailure;
        }

        Contents = contents;
        WriteCount++;
    }

    public void Delete()
    {
        if (DeleteFailure is not null)
        {
            throw DeleteFailure;
        }

        Contents = null;
    }
}
