namespace LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;

/// <summary>
/// For a handler that changes the approved count or the total of catalog entries but not the players' file
/// (#1968). Through this interface it cannot schedule a rebuild. A handler that schedules a rebuild gets this
/// count too, so none needs both.
/// </summary>
internal interface ICatalogProgressRefreshScheduler
{
    /// <summary>
    /// Call it right after the commit. Never blocks: it only adds a signal for the background worker.
    /// </summary>
    void ScheduleCatalogCount();
}
