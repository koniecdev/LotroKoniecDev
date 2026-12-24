using System.Diagnostics.Metrics;

namespace LotroKoniecDev.TranslationSystem.API.Messaging;

/// <summary>
/// What the account event consumer last saw at the broker (#1087). The deep health check reads it here, and
/// two Grafana rules read it as metrics. The sign-in server reports its e-mail consumer under the same
/// metric names, so one rule covers both.
/// </summary>
internal sealed class AccountConsumerStatus
{
    public const string MeterName = "LotroKoniecDev.TranslationSystem.Messaging";
    public const string AttachedGaugeName = "lotro.broker.consumer.attached";
    public const string ParkedMessagesGaugeName = "lotro.broker.parked_messages";

    private const string QueueTag = "queue";
    private const long NotCountedYet = -1;

    private bool _isAttached;
    private long _parkedMessages = NotCountedYet;

    public bool IsAttached => Volatile.Read(ref _isAttached);

    public void ReportAttached(bool isAttached) => Volatile.Write(ref _isAttached, isAttached);

    public void ReportParkedMessages(uint count) => Volatile.Write(ref _parkedMessages, count);

    public AccountConsumerStatus(IMeterFactory meterFactory)
    {
        Meter meter = meterFactory.Create(MeterName);
        meter.CreateObservableGauge(
            AttachedGaugeName,
            () => new Measurement<long>(
                IsAttached ? 1 : 0,
                new KeyValuePair<string, object?>(QueueTag, AccountEventsTopology.ErasedQueue)),
            unit: "{consumer}",
            description: "1 while the consumer is attached to its queue, 0 while it is not.");
        meter.CreateObservableGauge(
            ParkedMessagesGaugeName,
            MeasureParkedMessages,
            unit: "{message}",
            description: "Messages in the parking queue, which wait for a person. Not reported before the first count.");
    }

    /// <summary>
    /// Nothing before the first count: a zero nobody counted would say that the queue is empty.
    /// </summary>
    private IEnumerable<Measurement<long>> MeasureParkedMessages()
    {
        long parkedMessages = Volatile.Read(ref _parkedMessages);
        return parkedMessages == NotCountedYet
            ? []
            : [new Measurement<long>(parkedMessages, new KeyValuePair<string, object?>(QueueTag, AccountEventsTopology.ErasedDeadLetterQueue))];
    }
}
