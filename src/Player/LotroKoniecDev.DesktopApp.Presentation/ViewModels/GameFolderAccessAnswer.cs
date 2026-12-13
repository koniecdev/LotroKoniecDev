namespace LotroKoniecDev.DesktopApp.Presentation.ViewModels;

public enum GameFolderAccessAnswer
{
    WholeFolder = 1,
    GameFileOnly,
    NotNow,

    /// <summary>The player saved the settings instead of an answer, so the question may be about another folder now.</summary>
    Withdrawn
}
