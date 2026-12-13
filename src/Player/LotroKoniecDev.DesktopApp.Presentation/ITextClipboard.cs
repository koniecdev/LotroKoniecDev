namespace LotroKoniecDev.DesktopApp.Presentation;

public interface ITextClipboard
{
    /// <returns><c>false</c> when no window is open to reach the clipboard through.</returns>
    Task<bool> SetTextAsync(string text);
}
