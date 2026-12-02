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
        var set = Build(ids);
        set.RevertBatchId = batchId;
        return set;
    }

    public ChangeSet RevertAll() => Build(JournalQueries.TweaksWithRevertibleChanges(journal.ReadAll().Entries));

    private static ChangeSet Build(IEnumerable<string> ids)
    {
        var set = new ChangeSet();
        set.ReplaceWith(ids.Select(id => KeyValuePair.Create(id, ChangeKind.Revert)));
        return set;
    }
}
