using System.Collections.ObjectModel;
using System.Globalization;
using ApexRig.App.Services;
using ApexRig.Core.Engine;
using ApexRig.Core.Impact;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ApexRig.App.Impact;

/// <param name="BeforeFraction">Bar length 0..1 relative to the larger of the two values.</param>
public sealed record MetricRow(string Label, string Unit, double? Before, double? After, string DeltaText, DeltaVerdict Verdict,
    string? Tooltip, double BeforeFraction, double AfterFraction)
{
    public string BeforeText => Format(Before);
    public string AfterText => Format(After);
    private string Format(double? v) => v is null ? "—" : $"{v.Value.ToString(v.Value >= 100 ? "N0" : "0.##", CultureInfo.CurrentCulture)} {Unit}".Trim();
}

/// <summary>
/// Impact page (Phase 2 spec §8): what's changed, grouped by what it affects, plus 60-second idle snapshots
/// compared with a noise band so small differences are never shown as gains.
/// </summary>
public sealed partial class ImpactViewModel : ObservableObject
{
    public const string Disclaimer = "Idle measurements, not gaming benchmarks.";
    private const string DpcIsrTooltip = "How long driver routines ran. Long-running routines are what usually cause audio crackle and input lag.";

    private static readonly Dictionary<MetricId, (string Label, string Unit, string? Tooltip)> Labels = new()
    {
        [MetricId.CommittedMemoryMb] = ("Idle memory in use", "MB", null),
        [MetricId.ProcessCount] = ("Running processes", "", null),
        [MetricId.RunningServices] = ("Running services", "", null),
        [MetricId.TimerResolutionMs] = ("Timer resolution", "ms", "Shown for reference; apps can change it at any time."),
        [MetricId.DpcAvgUs] = ("DPC execution time (avg)", "µs", DpcIsrTooltip),
        [MetricId.DpcMaxUs] = ("DPC execution time (max)", "µs", DpcIsrTooltip),
        [MetricId.IsrAvgUs] = ("ISR execution time (avg)", "µs", DpcIsrTooltip),
        [MetricId.IsrMaxUs] = ("ISR execution time (max)", "µs", DpcIsrTooltip),
        [MetricId.BootDurationSec] = ("Last boot duration", "s", null),
    };

    private readonly CatalogState _state;
    private readonly SnapshotEngine _engine;
    private readonly SnapshotStore _store;
    private readonly Func<DateTimeOffset> _lastBoot;
    private CancellationTokenSource? _cts;

    public ImpactViewModel(CatalogState state, SnapshotEngine engine, SnapshotStore store, Func<DateTimeOffset> lastBoot)
    {
        _state = state;
        _engine = engine;
        _store = store;
        _lastBoot = lastBoot;

        var load = store.Load();
        foreach (var s in load.Snapshots) Snapshots.Add(s);
        if (load.WasCorrupt) Warning = "Saved snapshots couldn't be read (the file was damaged), so they're not shown.";
        SelectNewestPair();
        NewLabel = DefaultLabel();
        Summary = BuildSummary();
        state.Refreshed += (_, _) => Summary = BuildSummary();
    }

    public ObservableCollection<Snapshot> Snapshots { get; } = [];

    [ObservableProperty] public partial ImpactSummary Summary { get; private set; }
    [ObservableProperty] public partial Snapshot? Before { get; set; }
    [ObservableProperty] public partial Snapshot? After { get; set; }
    [ObservableProperty] public partial IReadOnlyList<MetricRow> Rows { get; private set; } = [];
    [ObservableProperty] public partial bool IsSampling { get; private set; }
    [ObservableProperty] public partial double Progress { get; private set; }
    [ObservableProperty] public partial string NewLabel { get; set; }
    [ObservableProperty] public partial string? Warning { get; private set; }

    public string DisclaimerText => Disclaimer;

    partial void OnBeforeChanged(Snapshot? value) => Rows = BuildRows();
    partial void OnAfterChanged(Snapshot? value) => Rows = BuildRows();

    [RelayCommand]
    private async Task TakeSnapshot()
    {
        if (IsSampling) return;
        _cts = new CancellationTokenSource();
        Warning = null;
        IsSampling = true;
        Progress = 0;
        try
        {
            var applied = _state.Status.Values.Where(s => s.State == TweakState.Applied).Select(s => s.TweakId).ToList();
            var label = string.IsNullOrWhiteSpace(NewLabel) ? DefaultLabel() : NewLabel.Trim();
            var snap = await _engine.TakeAsync(label, applied, new Progress<double>(p => Progress = p), _cts.Token);
            _store.Add(snap);
            Snapshots.Add(snap);
            SelectNewestPair();
            NewLabel = DefaultLabel();
        }
        catch (OperationCanceledException) { /* cancelled: nothing saved */ }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Warning = $"The snapshot couldn't be completed, so nothing was saved: {ex.Message}";
        }
        finally
        {
            IsSampling = false;
            _cts.Dispose();
            _cts = null;
        }
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    [RelayCommand]
    private void Delete(Snapshot? s)
    {
        if (s is null) return;
        _store.Delete(s.Id);
        Snapshots.Remove(s);
        SelectNewestPair();
    }

    private string DefaultLabel() => Snapshots.Count == 0 ? "Before" : "After";

    private void SelectNewestPair()
    {
        var ordered = Snapshots.OrderBy(s => s.At).ToList();
        After = ordered.LastOrDefault();
        Before = ordered.Count >= 2 ? ordered[^2] : null;
    }

    private ImpactSummary BuildSummary() =>
        ImpactSummary.Build(_state.Catalog, _state.Status, _state.Journal.Entries, _lastBoot());

    private IReadOnlyList<MetricRow> BuildRows()
    {
        if (Before is null || After is null) return [];
        var reasons = Before.Metrics.Concat(After.Metrics).Where(m => m.UnavailableReason is not null)
            .GroupBy(m => m.Id).ToDictionary(g => g.Key, g => g.First().UnavailableReason!);
        return SnapshotComparer.Compare(Before, After).Select(c =>
        {
            var (label, unit, tip) = Labels[c.Id];
            var max = Math.Max(c.Before ?? 0, c.After ?? 0);
            var delta = c.Verdict switch
            {
                DeltaVerdict.Unavailable => $"Unavailable: {reasons.GetValueOrDefault(c.Id, "not measured")}",
                DeltaVerdict.NoMeaningfulChange => "No meaningful change",
                DeltaVerdict.Informational => c.DeltaPercent is { } i ? $"{i:+0.#;-0.#;0}% (for reference)" : "For reference",
                _ => c.DeltaPercent is { } p ? $"{p:+0.#;-0.#;0}%" : c.After > c.Before ? "Higher" : "Lower",
            };
            return new MetricRow(label, unit, c.Before, c.After, delta, c.Verdict, tip,
                max > 0 ? (c.Before ?? 0) / max : 0, max > 0 ? (c.After ?? 0) / max : 0);
        }).ToList();
    }
}
