using ApexRig.App.Impact;
using ApexRig.Core.Catalog;
using ApexRig.Core.Impact;
using ApexRig.Core.Tests.Fakes;
using static ApexRig.Core.Tests.Fakes.TweakBuilder;

namespace ApexRig.App.Tests.Impact;

public sealed class ImpactViewModelTests : IDisposable
{
    private readonly TestWorld _w = new(Safe("a.a").With(t => t with { Affects = ["Privacy"] }), Safe("b.b").With(t => t with { Affects = ["Gaming"] }));
    private readonly string _dir = Directory.CreateTempSubdirectory("apexrig-impact").FullName;
    private string StoreFile => Path.Combine(_dir, "snapshots.json");
    public void Dispose() { _w.Dispose(); Directory.Delete(_dir, true); }

    private sealed class FakeCollector(Func<IReadOnlyList<MetricValue>> values, bool waitForCancel = false) : IMetricCollector
    {
        public async Task<IReadOnlyList<MetricValue>> CollectAsync(TimeSpan duration, IProgress<double>? progress, CancellationToken ct)
        {
            if (waitForCancel) await Task.Delay(Timeout.Infinite, ct);
            progress?.Report(1);
            return values();
        }
    }

    private static IReadOnlyList<MetricValue> All(double mem) =>
    [
        new(MetricId.CommittedMemoryMb, mem, 10, null),
        new(MetricId.ProcessCount, 100, 0, null),
        MetricValue.Unavailable(MetricId.DpcAvgUs, "Kernel event tracing is in use by another tool"),
        new(MetricId.DpcMaxUs, 120, 5, null),
        new(MetricId.TimerResolutionMs, 15.6, 0, null),
    ];

    private double _mem = 4000;
    private ImpactViewModel Vm(IMetricCollector? c = null) => new(_w.State,
        new SnapshotEngine(c ?? new FakeCollector(() => All(_mem)), TimeProvider.System), new SnapshotStore(StoreFile),
        () => DateTimeOffset.UtcNow.AddHours(-1));

    [Fact]
    public void Summary_rebuilds_on_refresh()
    {
        var vm = Vm();
        vm.Summary.Groups.ShouldBeEmpty();
        _w.MarkApplied("a.a");
        _w.State.Refresh();
        vm.Summary.Groups.Single().Affects.ShouldBe("Privacy");
    }

    [Fact]
    public async Task NewLabel_defaults_Before_then_After()
    {
        var vm = Vm();
        vm.NewLabel.ShouldBe("Before");
        await vm.TakeSnapshotCommand.ExecuteAsync(null);
        vm.NewLabel.ShouldBe("After");
    }

    [Fact]
    public async Task Take_snapshot_adds_and_selects_newest_as_after()
    {
        var vm = Vm();
        await vm.TakeSnapshotCommand.ExecuteAsync(null);
        _mem = 3000;
        await vm.TakeSnapshotCommand.ExecuteAsync(null);
        vm.Snapshots.Count.ShouldBe(2);
        vm.Before!.Label.ShouldBe("Before");
        vm.After!.Label.ShouldBe("After");
        vm.Rows.Single(r => r.Label == "Idle memory in use").Verdict.ShouldBe(DeltaVerdict.Better);
        new SnapshotStore(StoreFile).Load().Snapshots.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Rows_use_execution_time_labels_not_latency()
    {
        var vm = Vm();
        await vm.TakeSnapshotCommand.ExecuteAsync(null);
        await vm.TakeSnapshotCommand.ExecuteAsync(null);
        vm.Rows.Select(r => r.Label).ShouldContain("DPC execution time (max)");
        vm.Rows.ShouldAllBe(r => !r.Label.Contains("latency", StringComparison.OrdinalIgnoreCase));
        vm.Rows.Single(r => r.Label == "DPC execution time (max)").Tooltip!.ShouldContain("audio crackle");
    }

    [Fact]
    public async Task Unavailable_metric_row_shows_reason()
    {
        var vm = Vm();
        await vm.TakeSnapshotCommand.ExecuteAsync(null);
        await vm.TakeSnapshotCommand.ExecuteAsync(null);
        var row = vm.Rows.Single(r => r.Label == "DPC execution time (avg)");
        row.Verdict.ShouldBe(DeltaVerdict.Unavailable);
        row.DeltaText.ShouldBe("Unavailable: Kernel event tracing is in use by another tool");
    }

    [Fact]
    public async Task Same_values_read_as_no_meaningful_change()
    {
        var vm = Vm();
        await vm.TakeSnapshotCommand.ExecuteAsync(null);
        await vm.TakeSnapshotCommand.ExecuteAsync(null);
        vm.Rows.Single(r => r.Label == "Idle memory in use").DeltaText.ShouldBe("No meaningful change");
    }

    [Fact]
    public void Corrupt_store_sets_warning()
    {
        File.WriteAllText(StoreFile, "{ broken");
        Vm().Warning!.ShouldContain("couldn't be read");
    }

    [Fact]
    public async Task Cancel_stops_sampling_without_adding()
    {
        var vm = Vm(new FakeCollector(() => All(1), waitForCancel: true));
        var running = vm.TakeSnapshotCommand.ExecuteAsync(null);
        vm.IsSampling.ShouldBeTrue();
        vm.CancelCommand.Execute(null);
        await running;
        vm.IsSampling.ShouldBeFalse();
        vm.Snapshots.ShouldBeEmpty();
    }

    [Fact]
    public void Disclaimer_text_exact() => ImpactViewModel.Disclaimer.ShouldBe("Idle measurements, not gaming benchmarks.");

    private sealed class ThrowingCollector : IMetricCollector
    {
        public Task<IReadOnlyList<MetricValue>> CollectAsync(TimeSpan duration, IProgress<double>? progress, CancellationToken ct) =>
            throw new InvalidOperationException("WMI exploded");
    }

    [Fact]
    public async Task Snapshot_failure_sets_warning_and_saves_nothing()
    {
        var vm = Vm(new ThrowingCollector());
        await vm.TakeSnapshotCommand.ExecuteAsync(null);
        vm.Warning!.ShouldContain("WMI exploded");
        vm.Snapshots.ShouldBeEmpty();
        vm.IsSampling.ShouldBeFalse();
    }
}
