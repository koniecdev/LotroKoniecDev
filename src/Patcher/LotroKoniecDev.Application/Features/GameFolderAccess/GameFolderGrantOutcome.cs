namespace LotroKoniecDev.Application.Features.GameFolderAccess;

public enum GameFolderGrantOutcome
{
    Granted = 1,

    /// <summary>The player said "No" at the Windows prompt, and nothing changed.</summary>
    PromptDeclined
}
