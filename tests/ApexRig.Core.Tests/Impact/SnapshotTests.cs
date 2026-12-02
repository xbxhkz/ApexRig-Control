using ApexRig.Core.Impact;

namespace ApexRig.Core.Tests.Impact;

public class SnapshotComparerTests
{
    private static Snapshot S(params MetricValue[] m) => new(Guid.NewGuid(), "x", DateTimeOffset.UtcNow, [], m);
    private static MetricValue V(MetricId id, double? v, double sd = 0) => new(id, v, sd, v is null ? "n/a" : null);
    private static MetricComparison C(MetricValue before, MetricValue after) => SnapshotComparer.Compare(S(before), S(after)).Single();

    [Fact]
    public void Within_band_is_no_meaningful_change() =>
        C(V(MetricId.CommittedMemoryMb, 4000, 50), V(MetricId.CommittedMemoryMb, 3920, 40)).Verdict.ShouldBe(DeltaVerdict.NoMeaningfulChange); // band = 120

    [Fact]
    public void Outside_band_lower_is_better()
    {
        var c = C(V(MetricId.CommittedMemoryMb, 4000, 20), V(MetricId.CommittedMemoryMb, 3500, 20));
        c.Verdict.ShouldBe(DeltaVerdict.Better);
        c.DeltaPercent!.Value.ShouldBe(-12.5, 1e-9);
    }

    [Fact]
    public void Outside_band_higher_is_worse() =>
        C(V(MetricId.DpcMaxUs, 100, 5), V(MetricId.DpcMaxUs, 150, 5)).Verdict.ShouldBe(DeltaVerdict.Worse);

    [Fact]
    public void Band_uses_3_percent_floor_when_sd_tiny() =>
        C(V(MetricId.CommittedMemoryMb, 1000, 0), V(MetricId.CommittedMemoryMb, 975, 0)).Verdict.ShouldBe(DeltaVerdict.NoMeaningfulChange); // 2.5% < 3%

    [Fact]
    public void Counts_compare_exactly()
    {
        C(V(MetricId.ProcessCount, 120), V(MetricId.ProcessCount, 120)).Verdict.ShouldBe(DeltaVerdict.NoMeaningfulChange);
        C(V(MetricId.ProcessCount, 120), V(MetricId.ProcessCount, 119)).Verdict.ShouldBe(DeltaVerdict.Better);
        C(V(MetricId.RunningServices, 80), V(MetricId.RunningServices, 81)).Verdict.ShouldBe(DeltaVerdict.Worse);
    }

    [Fact]
    public void Boot_uses_10_percent_band()
    {
        C(V(MetricId.BootDurationSec, 30), V(MetricId.BootDurationSec, 28)).Verdict.ShouldBe(DeltaVerdict.NoMeaningfulChange);
        C(V(MetricId.BootDurationSec, 30), V(MetricId.BootDurationSec, 25)).Verdict.ShouldBe(DeltaVerdict.Better);
    }

    [Fact]
    public void Timer_is_informational() =>
        C(V(MetricId.TimerResolutionMs, 15.6), V(MetricId.TimerResolutionMs, 1)).Verdict.ShouldBe(DeltaVerdict.Informational);

    [Fact]
    public void Unavailable_on_either_side_is_unavailable_not_better()
    {
        C(V(MetricId.DpcAvgUs, null), V(MetricId.DpcAvgUs, 5)).Verdict.ShouldBe(DeltaVerdict.Unavailable);
        C(V(MetricId.DpcAvgUs, 50), V(MetricId.DpcAvgUs, null)).Verdict.ShouldBe(DeltaVerdict.Unavailable);
    }

    [Fact]
    public void Zero_before_gives_null_percent() =>
        C(V(MetricId.ProcessCount, 0), V(MetricId.ProcessCount, 3)).DeltaPercent.ShouldBeNull();

    [Fact]
    public void Metrics_present_in_only_one_snapshot_are_unavailable()
    {
        var r = SnapshotComparer.Compare(S(V(MetricId.ProcessCount, 1)), S(V(MetricId.RunningServices, 2)));
        r.Select(x => x.Id).OrderBy(x => x).ShouldBe([MetricId.ProcessCount, MetricId.RunningServices]);
        r.ShouldAllBe(x => x.Verdict == DeltaVerdict.Unavailable);
    }
}

public sealed class SnapshotStoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("apexrig-snap").FullName;
    private string File_ => Path.Combine(_dir, "snapshots.json");
    public void Dispose() => Directory.Delete(_dir, true);

    private static Snapshot Snap(string label) => new(Guid.NewGuid(), label, DateTimeOffset.UtcNow, ["a.a"],
        [new MetricValue(MetricId.CommittedMemoryMb, 4000, 12.5, null), MetricValue.Unavailable(MetricId.DpcAvgUs, "busy")]);

    [Fact]
    public void Store_roundtrip_and_delete()
    {
        var store = new SnapshotStore(File_);
        var a = Snap("Before");
        store.Add(a);
        store.Add(Snap("After"));
        var load = new SnapshotStore(File_).Load();
        load.WasCorrupt.ShouldBeFalse();
        load.Snapshots.Select(s => s.Label).ShouldBe(["Before", "After"]);
        load.Snapshots[0].Metrics.ShouldBe(a.Metrics);
        store.Delete(a.Id);
        new SnapshotStore(File_).Load().Snapshots.Select(s => s.Label).ShouldBe(["After"]);
    }

    [Fact]
    public void Corrupt_store_loads_empty_with_flag_and_next_add_rewrites()
    {
        File.WriteAllText(File_, "[{ not json");
        var store = new SnapshotStore(File_);
        var load = store.Load();
        load.WasCorrupt.ShouldBeTrue();
        load.Snapshots.ShouldBeEmpty();
        store.Add(Snap("Fresh"));
        var again = store.Load();
        again.WasCorrupt.ShouldBeFalse();
        again.Snapshots.Single().Label.ShouldBe("Fresh");
    }

    private const string Good = """{"Id":"11111111-1111-1111-1111-111111111111","Label":"Good","At":"2026-12-01T20:00:00+00:00","AppliedTweakIds":[],"Metrics":[{"Id":"ProcessCount","Value":5,"StdDev":0,"UnavailableReason":null}]}""";

    [Theory]
    [InlineData("null")]
    [InlineData("""{"Id":"22222222-2222-2222-2222-222222222222","Label":"x","At":"2026-12-01T20:00:00+00:00","AppliedTweakIds":[],"Metrics":null}""")]
    [InlineData("""{"Id":"33333333-3333-3333-3333-333333333333","Label":"x","At":"2026-12-01T20:00:00+00:00","AppliedTweakIds":[],"Metrics":[{"Id":"ProcessCount","Value":1,"StdDev":0},{"Id":"ProcessCount","Value":2,"StdDev":0}]}""")]
    [InlineData("""{"Id":"44444444-4444-4444-4444-444444444444","Label":"x","At":"2026-12-01T20:00:00+00:00","AppliedTweakIds":[],"Metrics":[{"Id":"NotAMetric","Value":1,"StdDev":0}]}""")]
    public void Semantically_bad_entry_is_skipped_and_flagged_good_ones_kept(string bad)
    {
        File.WriteAllText(File_, $"[{Good},{bad}]");
        var load = new SnapshotStore(File_).Load();
        load.WasCorrupt.ShouldBeTrue();
        load.Snapshots.Select(s => s.Label).ShouldBe(["Good"]);
    }

    [Fact]
    public void Unreadable_file_is_kept_aside_as_bad_before_rewriting()
    {
        File.WriteAllText(File_, "[{ not json");
        new SnapshotStore(File_).Add(Snap("Fresh"));
        File.Exists(File_ + ".bad").ShouldBeTrue();
        File.ReadAllText(File_ + ".bad").ShouldBe("[{ not json");
    }

    [Fact]
    public void Missing_file_is_empty_not_corrupt() => new SnapshotStore(File_).Load().ShouldBe(new SnapshotLoad([], false), new LoadComparer());

    private sealed class LoadComparer : IEqualityComparer<SnapshotLoad>
    {
        public bool Equals(SnapshotLoad? a, SnapshotLoad? b) => a!.WasCorrupt == b!.WasCorrupt && a.Snapshots.Count == b.Snapshots.Count;
        public int GetHashCode(SnapshotLoad o) => 0;
    }
}

public class SnapshotEngineTests
{
    private sealed class FakeCollector(IReadOnlyList<MetricValue> values) : IMetricCollector
    {
        public TimeSpan? Duration { get; private set; }
        public Task<IReadOnlyList<MetricValue>> CollectAsync(TimeSpan duration, IProgress<double>? progress, CancellationToken ct)
        {
            Duration = duration;
            progress?.Report(1);
            return Task.FromResult(values);
        }
    }

    [Fact]
    public async Task Engine_passes_duration_and_labels_snapshot_with_applied_ids()
    {
        var c = new FakeCollector([new MetricValue(MetricId.ProcessCount, 100, 0, null)]);
        var s = await new SnapshotEngine(c, TimeProvider.System).TakeAsync("Before", ["a.a", "b.b"], null, TestContext.Current.CancellationToken);
        c.Duration.ShouldBe(SnapshotEngine.SampleDuration);
        SnapshotEngine.SampleDuration.ShouldBe(TimeSpan.FromSeconds(60));
        s.Label.ShouldBe("Before");
        s.AppliedTweakIds.ShouldBe(["a.a", "b.b"]);
        s.Metrics.Single().Value.ShouldBe(100);
    }

    [Fact]
    public async Task Engine_completes_when_collector_reports_unavailable_rows()
    {
        var c = new FakeCollector([MetricValue.Unavailable(MetricId.DpcAvgUs, "Kernel event tracing is in use")]);
        var s = await new SnapshotEngine(c, TimeProvider.System).TakeAsync("x", [], null, TestContext.Current.CancellationToken);
        s.Metrics.Single().UnavailableReason!.ShouldContain("in use");
    }
}
