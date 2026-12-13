namespace LotroKoniecDev.DesktopApp.Presentation;

/// <summary>
/// Windows Explorer opens a folder or a web address for the app. The app runs as administrator, and a browser
/// it started itself would too.
/// </summary>
public interface IExplorer
{
    /// <returns><c>false</c> when Explorer did not start, so the caller shows the target as text.</returns>
    bool Open(string target);
}
