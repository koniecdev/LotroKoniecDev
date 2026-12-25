using System.Collections.Concurrent;
using OpenTelemetry;
using OpenTelemetry.Metrics;

namespace LotroKoniecDev.Tests.Shared;

/// <summary>
/// Remembers the names a host exports, which proves that its start-up code adds the meter: without that,
/// the metric never leaves the process and nothing else fails. Names only, because a meter provider hears
/// every host in the test process, so a value could come from another one.
/// </summary>
internal sealed class MetricNameExporter : BaseExporter<Metric>
{
    private readonly ConcurrentDictionary<string, bool> _exported = new();

    public IReadOnlyCollection<string> Names => [.. _exported.Select(entry => entry.Key)];

    public override ExportResult Export(in Batch<Metric> batch)
    {
        foreach (Metric metric in batch)
        {
            _exported.TryAdd(metric.Name, true);
        }

        return ExportResult.Success;
    }
}
