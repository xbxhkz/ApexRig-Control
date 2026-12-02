using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace ApexRig.Windows.Metrics;

public sealed record DpcIsrStats(
    IReadOnlyList<double> DpcAvgPerSecUs, IReadOnlyList<double> DpcMaxPerSecUs,
    IReadOnlyList<double> IsrAvgPerSecUs, IReadOnlyList<double> IsrMaxPerSecUs, string? UnavailableReason)
{
    public static DpcIsrStats Unavailable(string reason) => new([], [], [], [], reason);
}

public interface IDpcIsrSampler
{
    /// <summary>Never throws for measurement problems; returns <see cref="DpcIsrStats.Unavailable"/> with a reason.</summary>
    DpcIsrStats Run(TimeSpan duration, CancellationToken ct);
}

/// <summary>
/// Samples how long DPC and ISR routines run, via a kernel ETW session (TraceEvent). Uses its own private
/// kernel session name so it can coexist with tools like LatencyMon on Windows 8+; if the session still can't
/// start, it reports why instead of throwing (Phase 2 spec §8.2, Review Focus 3).
/// </summary>
public sealed class KernelDpcIsrSampler : IDpcIsrSampler
{
    public const string SessionName = "ApexRig-DpcIsr";

    public DpcIsrStats Run(TimeSpan duration, CancellationToken ct)
    {
        if (TraceEventSession.IsElevated() != true)
            return DpcIsrStats.Unavailable("Measuring driver routines needs administrator rights.");

        var dpc = new List<(double Ms, double Us)>();
        var isr = new List<(double Ms, double Us)>();
        var gate = new object();
        TraceEventSession? session = null;
        try
        {
            session = new TraceEventSession(SessionName) { StopOnDispose = true };
            session.EnableKernelProvider(KernelTraceEventParser.Keywords.DeferedProcedureCalls | KernelTraceEventParser.Keywords.Interrupt);
            var kernel = session.Source.Kernel;
            void Dpc(double at, double ms) { lock (gate) dpc.Add((at, ms * 1000)); }
            kernel.PerfInfoDPC += d => Dpc(d.TimeStampRelativeMSec, d.ElapsedTimeMSec);
            kernel.PerfInfoThreadedDPC += d => Dpc(d.TimeStampRelativeMSec, d.ElapsedTimeMSec);
            kernel.PerfInfoTimerDPC += d => Dpc(d.TimeStampRelativeMSec, d.ElapsedTimeMSec);
            kernel.PerfInfoISR += d => { lock (gate) isr.Add((d.TimeStampRelativeMSec, d.ElapsedTimeMSec * 1000)); };

            var pump = Task.Run(() => session.Source.Process());
            ct.WaitHandle.WaitOne(duration);
            session.Stop();
            pump.Wait(TimeSpan.FromSeconds(5));
            if (session.EventsLost > 0)
                return DpcIsrStats.Unavailable($"Windows dropped {session.EventsLost} trace events, so the timings would be incomplete.");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            // Any failure here (session in use, blocked, a faulted event pump) must cost only these rows,
            // never the whole snapshot (Phase 2 spec §8.2, Review Focus 3).
            var inner = ex is AggregateException ae ? ae.Flatten().InnerException ?? ex : ex;
            return DpcIsrStats.Unavailable($"Kernel event tracing is in use by another tool or blocked ({inner.Message}).");
        }
        finally
        {
            session?.Dispose();
        }

        lock (gate)
        {
            var (dAvg, dMax) = PerSecond(dpc);
            var (iAvg, iMax) = PerSecond(isr);
            return new DpcIsrStats(dAvg, dMax, iAvg, iMax, null);
        }
    }

    private static (List<double> Avg, List<double> Max) PerSecond(List<(double Ms, double Us)> events)
    {
        var buckets = events.GroupBy(e => (int)(e.Ms / 1000)).OrderBy(g => g.Key).ToList();
        return (buckets.Select(g => g.Average(e => e.Us)).ToList(), buckets.Select(g => g.Max(e => e.Us)).ToList());
    }
}
