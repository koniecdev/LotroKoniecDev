namespace LotroKoniecDev.Application.Features.GameFolderAccess;

public enum GameFolderAccessState
{
    /// <summary>The app can write to the game file, or another reason than the rights stops it.</summary>
    NotNeeded = 1,

    /// <summary>Windows refuses the write, and the app may ask for the rights.</summary>
    ConsentNeeded,

    /// <summary>Windows refuses the write, and the app may not ask for the rights to this folder.</summary>
    Refused
}
