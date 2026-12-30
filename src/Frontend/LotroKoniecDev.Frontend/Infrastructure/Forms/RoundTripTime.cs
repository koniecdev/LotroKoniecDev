using System.Globalization;

namespace LotroKoniecDev.Frontend.Infrastructure.Forms;

/// <summary>A row's last change time in a hidden form field. The format keeps the stored microseconds.</summary>
internal static class RoundTripTime
{
    private const string Format = "O";

    public static string Write(DateTimeOffset time) => time.ToString(Format, CultureInfo.InvariantCulture);

    /// <summary>A missing or unreadable time becomes the default, which the API refuses.</summary>
    public static DateTimeOffset Read(string? field) =>
        DateTimeOffset.TryParseExact(field, Format, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset time)
            ? time
            : default;
}
