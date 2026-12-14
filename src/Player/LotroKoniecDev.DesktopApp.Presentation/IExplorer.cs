namespace LotroKoniecDev.DesktopApp.Presentation;

/// <summary>
/// Windows Explorer opens a folder or a web address for the app, as if the player had opened it. The app can
/// still run with admin rights, with UAC off, and a browser it started itself would get them too.
/// </summary>
public interface IExplorer
{
    /// <returns><c>false</c> when Explorer did not start, so the caller shows the target as text.</returns>
    bool Open(string target);
}
