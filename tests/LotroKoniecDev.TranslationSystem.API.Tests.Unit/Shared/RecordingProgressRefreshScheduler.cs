using LotroKoniecDev.TranslationSystem.API.Features.Progress;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared;

/// <summary>
/// The scheduler is internal, which NSubstitute cannot proxy. It writes into a shared call list, so a test
/// can check that the signal comes after the commit.
/// </summary>
internal sealed class RecordingProgressRefreshScheduler : IPublicProgressRefreshScheduler
{
    private readonly List<string> _callOrder;

    public void ScheduleRefresh() => _callOrder.Add(nameof(IPublicProgressRefreshScheduler.ScheduleRefresh));

    public RecordingProgressRefreshScheduler(List<string> callOrder)
    {
        _callOrder = callOrder;
    }
}
