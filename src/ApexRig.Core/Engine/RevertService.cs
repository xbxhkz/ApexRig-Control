using ApexRig.Core.Journal;

namespace ApexRig.Core.Engine;

/// <summary>Builds revert change sets from the journal. Executing them goes through the normal plan/apply path.</summary>
public sealed class RevertService(IJournal journal)
{
    public ChangeSet RevertBatch(Guid batchId)
    {
        var all = journal.ReadAll().Entries;
        var ids = all.Where(e => e.BatchId == batchId && e.Kind == JournalKind.Before && e.TweakId is not null)
            .Select(e => e.TweakId!).Distinct()
            .Where(id => JournalQueries.RevertibleBefores(all, id).Any(b => b.BatchId == batchId));
        var set = Build(all, ids);
        set.RevertBatchId = batchId;
        return set;
    }

    public ChangeSet RevertAll()
    {
        var all = journal.ReadAll().Entries;
        return Build(all, JournalQueries.TweaksWithRevertibleChanges(all));
    }

    /// <summary>
    /// Newest change first (the planner keeps this order among reverts with no dependencies between them). Undoing in
    /// reverse apply order matters when changes overlap, e.g. AMD Anti-Lag and Chill, which the driver switches off
    /// for each other: undoing the older one first would leave the newer one's "before" state behind.
    /// </summary>
    private static ChangeSet Build(IReadOnlyList<JournalEntry> all, IEnumerable<string> ids)
    {
        var newest = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < all.Count; i++)
            if (all[i] is { Kind: JournalKind.Before, TweakId: { } id }) newest[id] = i;
        var set = new ChangeSet();
        set.ReplaceWith(ids.OrderByDescending(id => newest.GetValueOrDefault(id, -1))
            .Select(id => KeyValuePair.Create(id, ChangeKind.Revert)));
        return set;
    }
}
