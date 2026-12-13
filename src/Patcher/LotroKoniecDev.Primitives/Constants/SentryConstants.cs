namespace LotroKoniecDev.Primitives.Constants;

public static class SentryConstants
{
    /// <summary>
    /// The address of the Sentry project the desktop app's error reports go to, in the EU (ADR-0081 §4). It
    /// is public by design: it only lets a caller add reports, never read them.
    /// </summary>
    public const string Dsn =
        "https://de9fd3d6c90d53796b9c3fe92ba68dfd@o4512591855550464.ingest.de.sentry.io/4512591890088016";
}
