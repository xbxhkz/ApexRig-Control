using ApexRig.Core.Journal;

namespace ApexRig.Core.NvidiaDriver;

/// <summary>
/// After a clean install NVIDIA's settings are back at the driver's defaults, so History must stop offering to
/// "revert" ApexRig's NVIDIA profile changes (that would write the old values over the reset driver).
/// </summary>
public static class NvidiaHistory
{
    public const string ClearedDetail = "NVIDIA clean install: settings reset";
    private const string NvidiaPrefix = "nvidia.";

    /// <summary>
    /// In a batch of its own (<see cref="ClearedDetail"/>), journals a <see cref="JournalKind.Reverted"/> for every
    /// still-revertible Before of every <c>nvidia.*</c> tweak, in the format <see cref="JournalQueries.RevertibleBefores"/>
    /// matches (same tweak id and action index, Detail = the Before's batch id). Nothing else is touched.
    /// </summary>
    /// <returns>How many Before entries were cleared; nothing is written when there are none.</returns>
    public static int ClearProfileChanges(IJournal journal, TimeProvider time)
    {
        var all = journal.ReadAll().Entries;
        var cleared = all
            .Where(e => e.Kind == JournalKind.Before && e.TweakId is not null && e.TweakId.StartsWith(NvidiaPrefix, StringComparison.Ordinal))
            .Select(e => e.TweakId!)
            .Distinct(StringComparer.Ordinal)
            .SelectMany(id => JournalQueries.RevertibleBefores(all, id))
            .ToList();
        if (cleared.Count == 0) return 0;

        var batch = Guid.NewGuid();
        var at = time.GetUtcNow();
        journal.Append(new JournalEntry(batch, at, JournalKind.BatchStarted, null, JournalEntry.MachineTarget, null, null, ClearedDetail));
        foreach (var b in cleared)
            journal.Append(new JournalEntry(batch, at, JournalKind.Reverted, b.TweakId, b.Target, b.ActionIndex, null, b.BatchId.ToString("D")));
        journal.Append(new JournalEntry(batch, at, JournalKind.BatchCompleted, null, JournalEntry.MachineTarget, null, null, null));
        return cleared.Count;
    }
}
