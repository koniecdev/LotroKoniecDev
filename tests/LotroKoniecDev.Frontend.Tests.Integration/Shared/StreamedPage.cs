using System.Text;

namespace LotroKoniecDev.Frontend.Tests.Integration.Shared;

/// <summary>Reads a streamed page part by part, so a test sees what the browser has before the rest arrives.</summary>
public static class StreamedPage
{
    public static async Task<string> ReadUntilAsync(StreamReader body, string marker, CancellationToken cancellationToken)
    {
        StringBuilder text = new();
        char[] buffer = new char[4096];
        while (!text.ToString().Contains(marker, StringComparison.Ordinal))
        {
            int read = await body.ReadAsync(buffer, cancellationToken);
            if (read == 0)
            {
                throw new InvalidOperationException($"The page ended before {marker}.");
            }

            text.Append(buffer, 0, read);
        }

        return text.ToString();
    }
}
