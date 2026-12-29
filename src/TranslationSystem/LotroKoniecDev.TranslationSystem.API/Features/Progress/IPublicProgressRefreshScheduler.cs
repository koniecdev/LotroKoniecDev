namespace LotroKoniecDev.TranslationSystem.API.Features.Progress;

/// <summary>
/// For a handler that changes the home page numbers but not the players' file (#1954). Through this interface
/// it cannot schedule a rebuild, which a save must never do (INV-8.5). A rebuild counts the numbers too, so no
/// handler needs both schedulers.
/// </summary>
internal interface IPublicProgressRefreshScheduler
{
    /// <summary>
    /// Call it right after the commit. Never blocks: it only adds a signal for the background worker.
    /// </summary>
    void ScheduleRefresh();
}
