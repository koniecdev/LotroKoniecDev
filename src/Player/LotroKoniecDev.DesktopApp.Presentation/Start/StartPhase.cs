namespace LotroKoniecDev.DesktopApp.Presentation.Start;

/// <summary>What the start window is doing, which decides the player's close (owner decision of 2026-12-08 on #1679).</summary>
public enum StartPhase
{
    Checking,
    Downloading,
    StartingInstaller,

    /// <summary>The installer runs and closes the app. A player's close works here, so a stuck installer never traps them.</summary>
    WaitingForInstaller,

    /// <summary>The start window has its outcome and hands over, or the app ends.</summary>
    Finished
}
