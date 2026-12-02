namespace ApexRig.Core.Impact;

/// <summary>What the Impact page measures (Phase 2 spec §8.2). DPC/ISR values are routine execution time, not latency.</summary>
public enum MetricId
{
    CommittedMemoryMb, ProcessCount, RunningServices, TimerResolutionMs,
    DpcAvgUs, DpcMaxUs, IsrAvgUs, IsrMaxUs, BootDurationSec,
}

/// <param name="Value">null when the metric couldn't be measured; <paramref name="UnavailableReason"/> says why.</param>
/// <param name="StdDev">Spread of the per-second samples (0 for single readings).</param>
public sealed record MetricValue(MetricId Id, double? Value, double StdDev, string? UnavailableReason)
{
    public static MetricValue Unavailable(MetricId id, string reason) => new(id, null, 0, reason);
}

public interface IMetricCollector
{
    /// <summary>Samples once per second for <paramref name="duration"/>. Never throws for an unavailable metric.</summary>
    Task<IReadOnlyList<MetricValue>> CollectAsync(TimeSpan duration, IProgress<double>? progress, CancellationToken ct);
}

public static class Stats
{
    public static double Mean(IReadOnlyCollection<double> xs) => xs.Count == 0 ? 0 : xs.Average();

    public static double StdDev(IReadOnlyCollection<double> xs)
    {
        if (xs.Count < 2) return 0;
        var m = xs.Average();
        return Math.Sqrt(xs.Sum(x => (x - m) * (x - m)) / (xs.Count - 1));
    }
}
