namespace LotroKoniecDev.DesktopApp.Presentation;

/// <summary>
/// Windows only remembers which program holds a copied text and asks it at the paste, so a text the player
/// marks and copies in the app is lost when the app closes. The exe gives the Windows one (ADR-0033).
/// </summary>
public interface IClipboardKeeper
{
    /// <summary>
    /// Call it on the UI thread when the app ends. It leaves another program's text alone, logs a failure and
    /// never throws.
    /// </summary>
    void KeepAfterExit();
}
