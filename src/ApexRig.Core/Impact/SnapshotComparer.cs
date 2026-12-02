namespace ApexRig.Core.Impact;

public enum MetricKind { LowerIsBetter, Informational, Count }
public enum DeltaVerdict { Better, Worse, NoMeaningfulChange, Unavailable, Informational }

public sealed record MetricComparison(MetricId Id, double? Before, double? After, double? DeltaPercent, DeltaVerdict Verdict);

/// <summary>
/// Honest before/after comparison (Phase 2 spec §8.2): a difference inside the noise band is "no meaningful
/// change", never a gain. Band = max(2 × the larger per-second SD, 3% of before); boot uses 10%; counts are exact.
/// </summary>
public static class SnapshotComparer
{
    public static MetricKind KindOf(MetricId id) => id switch
    {
        MetricId.ProcessCount or MetricId.RunningServices => MetricKind.Count,
        MetricId.TimerResolutionMs => MetricKind.Informational,
        _ => MetricKind.LowerIsBetter,
    };

    public static IReadOnlyList<MetricComparison> Compare(Snapshot before, Snapshot after)
    {
        var b = before.Metrics.ToDictionary(m => m.Id);
        var a = after.Metrics.ToDictionary(m => m.Id);
        return b.Keys.Union(a.Keys).OrderBy(id => id)
            .Select(id => Compare(id, b.GetValueOrDefault(id), a.GetValueOrDefault(id)))
            .ToList();
    }

    private static MetricComparison Compare(MetricId id, MetricValue? before, MetricValue? after)
    {
        double? bv = before?.Value, av = after?.Value;
        double? pct = bv is { } x && av is { } y && x != 0 ? (y - x) / x * 100 : null;
        if (bv is null || av is null) return new(id, bv, av, null, DeltaVerdict.Unavailable);

        var kind = KindOf(id);
        if (kind == MetricKind.Informational) return new(id, bv, av, pct, DeltaVerdict.Informational);

        var diff = av.Value - bv.Value;
        var band = kind == MetricKind.Count ? 0
            : id == MetricId.BootDurationSec ? 0.10 * Math.Abs(bv.Value)
            : Math.Max(2 * Math.Max(before!.StdDev, after!.StdDev), 0.03 * Math.Abs(bv.Value));

        var verdict = Math.Abs(diff) <= band ? DeltaVerdict.NoMeaningfulChange
            : diff < 0 ? DeltaVerdict.Better : DeltaVerdict.Worse;
        return new(id, bv, av, pct, verdict);
    }
}
