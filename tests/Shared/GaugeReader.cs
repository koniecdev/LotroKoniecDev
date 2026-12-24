using System.Diagnostics.Metrics;

namespace LotroKoniecDev.Tests.Shared;

/// <summary>
/// Reads the broker gauges of #1087. It listens only to the meters of the given factory, because every host in
/// the test process has gauges with the same names.
/// </summary>
internal static class GaugeReader
{
    private const string QueueTag = "queue";

    public static string? ReadUnit(IMeterFactory meterFactory, string gaugeName)
    {
        string? unit = null;
        using MeterListener listener = new()
        {
            InstrumentPublished = (instrument, _) =>
            {
                if (ReferenceEquals(instrument.Meter.Scope, meterFactory) && instrument.Name == gaugeName)
                {
                    unit = instrument.Unit;
                }
            }
        };
        listener.Start();
        return unit;
    }

    public static IReadOnlyList<GaugeValue> Read(IMeterFactory meterFactory, string gaugeName)
    {
        List<GaugeValue> values = [];
        using MeterListener listener = new()
        {
            InstrumentPublished = (instrument, meterListener) =>
            {
                if (ReferenceEquals(instrument.Meter.Scope, meterFactory) && instrument.Name == gaugeName)
                {
                    meterListener.EnableMeasurementEvents(instrument);
                }
            }
        };
        listener.SetMeasurementEventCallback<long>((_, value, tags, _) => values.Add(new GaugeValue(QueueOf(tags), value)));
        listener.Start();
        listener.RecordObservableInstruments();
        return values;
    }

    private static string? QueueOf(ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        foreach ((string name, object? value) in tags)
        {
            if (name == QueueTag)
            {
                return value as string;
            }
        }

        return null;
    }
}

internal sealed record GaugeValue(string? Queue, long Value);
