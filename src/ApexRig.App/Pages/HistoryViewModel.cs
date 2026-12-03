using System.Collections.ObjectModel;
using ApexRig.App.Services;
using ApexRig.Core.Engine;
using ApexRig.Core.Journal;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ApexRig.App.Pages;

/// <param name="Kind">"Applied" for batches that changed things, "Undo" for batches that only reverted.</param>
public sealed record BatchRow(
    Guid BatchId, DateTimeOffset At, string Kind, string Titles, string RestorePointText,
    bool OwnBackup, bool Incomplete, bool CanRevert)
{
    public string When => At.ToLocalTime().ToString("g");
}

/// <summary>
/// The journal as a list of batches. Reverting stages Revert changes and runs the normal apply flow,
/// so undoing gets the same review, restore point and confirmations as applying.
/// </summary>
public sealed partial class HistoryViewModel : ObservableObject
{
    private readonly CatalogState _state;
    private readonly RevertService _revert;
    private readonly Func<ChangeSet, Task> _runApply;

    /// <param name="runApply">Runs the apply flow on a separate change set (never the shared Pending set).</param>
    public HistoryViewModel(CatalogState state, RevertService revert, Func<ChangeSet, Task> runApply)
    {
        _state = state;
        _revert = revert;
        _runApply = runApply;
        state.Refreshed += (_, _) => Update();
        Update();
    }

    public ObservableCollection<BatchRow> Batches { get; } = [];

    [ObservableProperty] public partial bool HasIncomplete { get; private set; }
    [ObservableProperty] public partial bool CanRevertAll { get; private set; }
    [ObservableProperty] public partial int CorruptLinesSkipped { get; private set; }
    [ObservableProperty] public partial string CorruptText { get; private set; } = "";

    [RelayCommand]
    private async Task RevertBatch(BatchRow? row)
    {
        if (row is null) return;
        await _runApply(_revert.RevertBatch(row.BatchId));
    }

    [RelayCommand]
    private async Task RevertAll()
    {
        await _runApply(_revert.RevertAll());
    }

    private void Update()
    {
        var all = _state.Journal.Entries;
        var incomplete = JournalQueries.IncompleteBatches(all).ToHashSet();
        var revertibleByTweak = all.Where(e => e.Kind == JournalKind.Before && e.TweakId is not null)
            .Select(e => e.TweakId!).Distinct()
            .ToDictionary(id => id, id => JournalQueries.RevertibleBefores(all, id).Select(b => b.BatchId).ToHashSet());

        Batches.Clear();
        foreach (var (id, at, tweakIds) in JournalQueries.Batches(all))
        {
            var entries = all.Where(e => e.BatchId == id).ToList();
            var notes = entries.Where(e => e.Kind == JournalKind.Note && e.Detail is not null).Select(e => e.Detail!).ToList();
            if (tweakIds.Count == 0 && notes.Count == 0) continue; // e.g. a batch blocked before any change
            var applied = entries.Any(e => e.Kind == JournalKind.Before && e.TweakId is not null);
            var rp = entries.LastOrDefault(e => e.Kind == JournalKind.RestorePoint)?.Detail ?? "";
            var cleared = entries.Any(e => e.Kind == JournalKind.BatchStarted &&
                                           e.Detail?.StartsWith("NVIDIA clean install", StringComparison.Ordinal) == true);
            Batches.Add(new BatchRow(
                id, at,
                cleared ? "Cleared by clean install"   // the driver reset these settings; nothing left to undo
                    : notes.Count > 0 && tweakIds.Count == 0 ? "Driver"    // recorded only; undone through Windows, not here
                    : entries.Any(e => e.Kind == JournalKind.Applied && e.Detail == BatchExecutor.ResetDetail) ? "Reset"
                    : applied ? "Applied" : "Undo",
                string.Join(", ", tweakIds.Select(t => _state.Catalog.Find(t)?.Title ?? t).Concat(notes)),
                rp.StartsWith(nameof(Core.Platform.RestorePointOutcome.Created), StringComparison.Ordinal)
                    ? "Restore point created"
                    : $"No restore point ({rp})",
                entries.Any(e => e.Kind == JournalKind.OwnBackupAcknowledged),
                incomplete.Contains(id),
                !cleared && applied && tweakIds.Any(t => revertibleByTweak.TryGetValue(t, out var b) && b.Contains(id))));
        }

        HasIncomplete = incomplete.Count > 0;
        CanRevertAll = revertibleByTweak.Values.Any(b => b.Count > 0);
        CorruptLinesSkipped = _state.Journal.CorruptLinesSkipped;
        CorruptText = CorruptLinesSkipped == 0 ? ""
            : $"{CorruptLinesSkipped} damaged line(s) in the change journal were skipped (usually from a power cut). " +
              "Changes recorded on those lines can't be undone automatically.";
    }
}
