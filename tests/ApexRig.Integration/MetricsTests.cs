using ApexRig.Core.Impact;
using ApexRig.Windows.Metrics;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace ApexRig.Integration;

public class MetricsTests
{
    private static SystemMetricCollector Collector() => new(new KernelDpcIsrSampler(), new BootDurationReader(), TimeProvider.System);

    [Fact]
    public void Committed_memory_is_positive()
    {
        Gate.Vm();
        SystemMetricCollector.CommittedMemoryMb().ShouldBeGreaterThan(100);
    }

    [Fact]
    public void Timer_resolution_between_0_5_and_15_6_ms()
    {
        Gate.Vm();
        SystemMetricCollector.TimerResolutionMs().ShouldBeInRange(0.49, 15.7);
    }

    [Fact]
    public void Process_and_service_counts_positive()
    {
        Gate.Vm();
        SystemMetricCollector.ProcessCount().ShouldBeGreaterThan(10);
        SystemMetricCollector.RunningServiceCount().ShouldBeGreaterThan(10);
    }

    [Fact]
    public void Boot_duration_positive_or_reason()
    {
        Gate.Vm();
        var seconds = new BootDurationReader().LastBootSeconds(out var reason);
        if (seconds is null) reason.ShouldNotBeNullOrWhiteSpace();
        else seconds.Value.ShouldBeGreaterThan(0);
    }

    [Fact]
    public void Dpc_isr_sampler_returns_samples_for_5s()
    {
        Gate.VmAdmin();
        var s = new KernelDpcIsrSampler().Run(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        s.UnavailableReason.ShouldBeNull();
        s.DpcAvgPerSecUs.Count.ShouldBeGreaterThanOrEqualTo(3);
    }

    /// <summary>Review Focus 3: another tool holding the kernel logger must not fail the sampler.</summary>
    [Fact]
    public void Dpc_isr_sampler_never_throws_when_kernel_logger_busy()
    {
        Gate.VmAdmin();
        using var other = new TraceEventSession(KernelTraceEventParser.KernelSessionName);
        other.EnableKernelProvider(KernelTraceEventParser.Keywords.Process);
        var s = Should.NotThrow(() => new KernelDpcIsrSampler().Run(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));
        if (s.UnavailableReason is null) s.DpcAvgPerSecUs.ShouldNotBeEmpty(); // a private session coexisted fine
        else s.UnavailableReason.ShouldContain("in use");
    }

    [Fact]
    public async Task Collector_never_throws_and_returns_all_metric_ids()
    {
        Gate.Vm();
        var values = await Collector().CollectAsync(TimeSpan.FromSeconds(3), null, TestContext.Current.CancellationToken);
        values.Select(v => v.Id).OrderBy(x => x).ShouldBe(Enum.GetValues<MetricId>().OrderBy(x => x));
        values.Single(v => v.Id == MetricId.CommittedMemoryMb).Value.ShouldNotBeNull();
        if (!Gate.IsAdmin) values.Single(v => v.Id == MetricId.DpcAvgUs).UnavailableReason.ShouldNotBeNull();
    }
}

/// <summary>Final review #3/#4: collection runs off the caller's (UI) context and survives sampler failures.</summary>
public class MetricsRobustnessTests
{
    private sealed class CountingContext : SynchronizationContext
    {
        public int Posts;
        public override void Post(SendOrPostCallback d, object? state) { Interlocked.Increment(ref Posts); ThreadPool.QueueUserWorkItem(_ => d(state)); }
        public override void Send(SendOrPostCallback d, object? state) { Interlocked.Increment(ref Posts); d(state); }
    }

    private sealed class ThrowingSampler(Exception ex) : IDpcIsrSampler
    {
        public DpcIsrStats Run(TimeSpan duration, CancellationToken ct) => throw ex;
    }

    [Fact]
    public async Task Collector_never_posts_back_to_the_callers_context()
    {
        Gate.Vm();
        var ctx = new CountingContext();
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(ctx);
        Task<IReadOnlyList<MetricValue>> t;
        try { t = new SystemMetricCollector(new KernelDpcIsrSampler(), new BootDurationReader(), TimeProvider.System).CollectAsync(TimeSpan.FromSeconds(2), null, CancellationToken.None); }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
        await t.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        ctx.Posts.ShouldBe(0);
    }

    [Fact]
    public async Task Unexpected_sampler_exception_becomes_unavailable_rows()
    {
        Gate.Vm();
        var values = await new SystemMetricCollector(new ThrowingSampler(new FileNotFoundException("boom")), new BootDurationReader(), TimeProvider.System)
            .CollectAsync(TimeSpan.FromSeconds(1), null, TestContext.Current.CancellationToken);
        values.Single(v => v.Id == MetricId.DpcAvgUs).UnavailableReason!.ShouldContain("boom");
        values.Single(v => v.Id == MetricId.CommittedMemoryMb).Value.ShouldNotBeNull();
    }
}
