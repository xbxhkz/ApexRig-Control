namespace ApexRig.Core.Journal;

public static class JournalQueries
{
    /// <summary>
    /// Batches that started but never recorded completion (crash or power loss mid-apply) and still have
    /// changes that haven't been undone. Once those changes are reverted the batch stops being reported.
    /// </summary>
    public static IReadOnlyList<Guid> IncompleteBatches(IReadOnlyList<JournalEntry> all)
    {
        var completed = all.Where(e => e.Kind == JournalKind.BatchCompleted).Select(e => e.BatchId).ToHashSet();
        var unfinished = all.Where(e => e.Kind == JournalKind.BatchStarted && !completed.Contains(e.BatchId))
                            .Select(e => e.BatchId).ToHashSet();
        var outstanding = new HashSet<Guid>();
        foreach (var tweakId in all.Where(e => e.Kind == JournalKind.Before && e.TweakId is not null && unfinished.Contains(e.BatchId))
                                   .Select(e => e.TweakId!).Distinct())
            foreach (var b in RevertibleBefores(all, tweakId))
                if (unfinished.Contains(b.BatchId)) outstanding.Add(b.BatchId);
        return all.Where(e => e.Kind == JournalKind.BatchStarted && outstanding.Contains(e.BatchId))
                  .Select(e => e.BatchId).Distinct().ToList();
    }

    /// <summary>
    /// Before entries for a tweak not yet undone, newest first. A Before counts whether or not an Applied
    /// followed it, because the change may have half-happened.
    /// </summary>
    public static IReadOnlyList<JournalEntry> RevertibleBefores(IReadOnlyList<JournalEntry> all, string tweakId)
    {
        var reverted = all
            .Where(e => e.Kind == JournalKind.Reverted && e.TweakId == tweakId && Guid.TryParse(e.Detail, out _))
            .Select(e => (Guid.Parse(e.Detail!), e.ActionIndex))
            .ToHashSet();
        return all
            .Select((e, i) => (e, i))
            .Where(x => x.e.Kind == JournalKind.Before && x.e.TweakId == tweakId && x.e.Snapshot is not null
                        && !reverted.Contains((x.e.BatchId, x.e.ActionIndex)))
            .OrderByDescending(x => x.e.At).ThenByDescending(x => x.i)
            .Select(x => x.e)
            .ToList();
    }

    /// <summary>Every tweak id that still has revertible Before entries.</summary>
    public static IReadOnlyList<string> TweaksWithRevertibleChanges(IReadOnlyList<JournalEntry> all) =>
        all.Where(e => e.Kind == JournalKind.Before && e.TweakId is not null)
           .Select(e => e.TweakId!).Distinct()
           .Where(id => RevertibleBefores(all, id).Count > 0)
           .ToList();

    public static IReadOnlyList<(Guid BatchId, DateTimeOffset At, IReadOnlyList<string> TweakIds)> Batches(IReadOnlyList<JournalEntry> all) =>
        all.GroupBy(e => e.BatchId)
           .Select(g => (g.Key, g.Min(e => e.At),
               (IReadOnlyList<string>)g.Where(e => e.TweakId is not null).Select(e => e.TweakId!).Distinct().ToList()))
           .OrderByDescending(b => b.Item2)
           .ToList();
}
