using LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared;

/// <summary>
/// The scheduler is internal, which NSubstitute cannot proxy. It writes into a shared call list, so a test
/// can check that the signal comes after the commit.
/// </summary>
internal sealed class RecordingCatalogProgressScheduler : ICatalogProgressRefreshScheduler
{
    private readonly List<string> _callOrder;

    public void ScheduleCatalogCount() => _callOrder.Add(nameof(ICatalogProgressRefreshScheduler.ScheduleCatalogCount));

    public RecordingCatalogProgressScheduler(List<string> callOrder)
    {
        _callOrder = callOrder;
    }
}
