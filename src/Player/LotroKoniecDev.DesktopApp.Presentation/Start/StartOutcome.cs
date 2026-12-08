namespace LotroKoniecDev.DesktopApp.Presentation.Start;

/// <summary>How the start window ends: it hands over to the main window, or the app ends.</summary>
/// <param name="Reason">The Polish line the main window shows about the update, or <c>null</c>.</param>
public sealed record StartOutcome(bool EndsTheApp, string? Reason)
{
    /// <summary>The installer ended with success while the app still ran. It starts the new version itself.</summary>
    public static StartOutcome EndApp { get; } = new(true, null);

    public static StartOutcome HandOver(string? reason) => new(false, reason);
}
