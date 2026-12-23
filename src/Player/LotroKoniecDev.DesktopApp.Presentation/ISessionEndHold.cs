namespace LotroKoniecDev.DesktopApp.Presentation;

/// <summary>
/// Holds a Windows shutdown, restart or log-off while a „Graj” run goes, with a reason Windows shows
/// on its "this app is preventing shutdown" screen (owner decision of 2026-12-06 on #42). The run's download
/// is not held (owner decision of 2026-12-23 on #1381), so a run that downloads holds twice: before it and
/// after it. The exe gives the Windows one, because Windows-only code lives there (ADR-0033). Windows can
/// still end the session: the player may choose "Shut down anyway", and a critical shutdown is never held.
/// </summary>
public interface ISessionEndHold
{
    /// <summary>Call it on the UI thread when a run starts, and when its download ends. It logs a failure and never throws.</summary>
    void Begin(string reason);

    /// <summary>Call it on the UI thread when the run's download starts, and when the run ends. It logs a failure and never throws.</summary>
    void End();
}
