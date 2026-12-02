using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using ApexRig.Core.Impact;
using ApexRig.Windows.Native;

namespace ApexRig.Windows.Metrics;

/// <summary>Collects every Impact metric; each one that can't be read becomes "unavailable" with a reason.</summary>
public sealed class SystemMetricCollector(IDpcIsrSampler dpcIsr, BootDurationReader boot, TimeProvider time) : IMetricCollector
{
    /// <summary>
    /// Runs entirely on the thread pool: WMI, process enumeration and event-log reads can take seconds and must
    /// never block the window that started the snapshot.
    /// </summary>
    public Task<IReadOnlyList<MetricValue>> CollectAsync(TimeSpan duration, IProgress<double>? progress, CancellationToken ct) =>
        Task.Run(() => CollectCoreAsync(duration, progress, ct), ct);

    private async Task<IReadOnlyList<MetricValue>> CollectCoreAsync(TimeSpan duration, IProgress<double>? progress, CancellationToken ct)
    {
        var dpcTask = Task.Run(() =>
        {
            try { return dpcIsr.Run(duration, ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { return DpcIsrStats.Unavailable($"Driver routine timing failed ({ex.Message})."); }
        }, ct);

        var memory = new List<double>();
        var start = time.GetTimestamp();
        while (time.GetElapsedTime(start) < duration)
        {
            ct.ThrowIfCancellationRequested();
            Try(() => memory.Add(CommittedMemoryMb()));
            progress?.Report(Math.Min(1, time.GetElapsedTime(start) / duration));
            await Task.Delay(TimeSpan.FromSeconds(1), time, ct).ConfigureAwait(false);
        }
        progress?.Report(1);

        var stats = await dpcTask.ConfigureAwait(false);
        var values = new List<MetricValue>
        {
            memory.Count > 0
                ? new MetricValue(MetricId.CommittedMemoryMb, Stats.Mean(memory), Stats.StdDev(memory), null)
                : MetricValue.Unavailable(MetricId.CommittedMemoryMb, "Memory usage couldn't be read."),
            Single(MetricId.ProcessCount, () => ProcessCount()),
            Single(MetricId.RunningServices, () => RunningServiceCount()),
            Single(MetricId.TimerResolutionMs, TimerResolutionMs),
            Series(MetricId.DpcAvgUs, stats.DpcAvgPerSecUs, stats.UnavailableReason, mean: true),
            Series(MetricId.DpcMaxUs, stats.DpcMaxPerSecUs, stats.UnavailableReason, mean: false),
            Series(MetricId.IsrAvgUs, stats.IsrAvgPerSecUs, stats.UnavailableReason, mean: true),
            Series(MetricId.IsrMaxUs, stats.IsrMaxPerSecUs, stats.UnavailableReason, mean: false),
        };
        var bootSeconds = boot.LastBootSeconds(out var reason);
        values.Add(bootSeconds is { } b ? new MetricValue(MetricId.BootDurationSec, b, 0, null) : MetricValue.Unavailable(MetricId.BootDurationSec, reason!));
        return values;
    }

    public static double CommittedMemoryMb()
    {
        if (!PerfNative.GetPerformanceInfo(out var info, (uint)Marshal.SizeOf<PerfNative.PERFORMANCE_INFORMATION>()))
            throw new InvalidOperationException("GetPerformanceInfo failed");
        return (double)info.CommitTotal * info.PageSize / (1024 * 1024);
    }

    public static int ProcessCount()
    {
        var all = Process.GetProcesses();
        foreach (var p in all) p.Dispose();
        return all.Length;
    }

    public static int RunningServiceCount()
    {
        using var searcher = new ManagementObjectSearcher(@"root\cimv2", "SELECT Name FROM Win32_Service WHERE State='Running'");
        using var results = searcher.Get();
        return results.Count;
    }

    public static double TimerResolutionMs()
    {
        var status = PerfNative.NtQueryTimerResolution(out _, out _, out var current);
        if (status != 0) throw new InvalidOperationException($"NtQueryTimerResolution failed (0x{status:X8})");
        return current / 10_000.0;
    }

    /// <summary>
    /// Per-second series: the value is the mean of per-second averages (for "avg") or the highest per-second
    /// maximum (for "max"); StdDev is the spread across seconds, which feeds the noise band.
    /// </summary>
    private static MetricValue Series(MetricId id, IReadOnlyList<double> perSecond, string? reason, bool mean)
    {
        if (reason is not null) return MetricValue.Unavailable(id, reason);
        if (perSecond.Count == 0) return MetricValue.Unavailable(id, "No driver routine events were recorded.");
        return new MetricValue(id, mean ? Stats.Mean(perSecond.ToList()) : perSecond.Max(), Stats.StdDev(perSecond.ToList()), null);
    }

    private static MetricValue Single(MetricId id, Func<double> read)
    {
        try { return new MetricValue(id, read(), 0, null); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return MetricValue.Unavailable(id, ex.Message);
        }
    }

    private static void Try(Action a)
    {
        try { a(); }
        catch (InvalidOperationException) { /* a missed sample just reduces the sample count */ }
    }
}
