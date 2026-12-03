using ApexRig.Core.Engine;
using ApexRig.Core.Journal;
using ApexRig.Core.NvidiaDriver;
using ApexRig.Core.Tests.Fakes;

namespace ApexRig.Core.Tests.NvidiaDriver;

public sealed class NvidiaHistoryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
    private readonly MemoryJournal _journal = new();
    private readonly FixedTime _time = new();

    private const string NvA = "nvidia.0123456789.00a879cf";
    private const string NvB = "nvidia.abcdefabcd.10f9dc81";
    private const string Power = "power.min-processor-state";

    private void Before(Guid batch, string tweak, int index, DateTimeOffset at)
    {
        ActionSnapshot snap = tweak.StartsWith("nvidia.", StringComparison.Ordinal)
            ? new NvidiaSnapshot("Base Profile", 0x00a879cf, 1)
            : new PowerSnapshot(Guid.Empty, Guid.Empty, Guid.Empty, 5, 5);
        _journal.Append(new JournalEntry(batch, at, JournalKind.BatchStarted, null, JournalEntry.MachineTarget, null, null, null));
        _journal.Append(new JournalEntry(batch, at, JournalKind.Before, tweak, JournalEntry.MachineTarget, index, snap, null));
        _journal.Append(new JournalEntry(batch, at, JournalKind.Applied, tweak, JournalEntry.MachineTarget, index, null, null));
        _journal.Append(new JournalEntry(batch, at, JournalKind.BatchCompleted, null, JournalEntry.MachineTarget, null, null, null));
    }

    private int Revertible(string tweak) => JournalQueries.RevertibleBefores(_journal.Entries, tweak).Count;

    [Fact]
    public void Clear_marks_nvidia_befores_unrevertible()
    {
        Guid b1 = Guid.NewGuid(), b2 = Guid.NewGuid(), undone = Guid.NewGuid();
        Before(b1, NvA, 0, Now.AddDays(-3));
        Before(b1, Power, 1, Now.AddDays(-3));
        Before(b2, NvA, 0, Now.AddDays(-2));
        Before(b2, NvB, 1, Now.AddDays(-2));
        Before(undone, NvB, 0, Now.AddDays(-1));
        _journal.Append(new JournalEntry(Guid.NewGuid(), Now.AddDays(-1), JournalKind.Reverted, NvB, JournalEntry.MachineTarget, 0, null,
            undone.ToString("D")));                                      // already undone by the user
        var before = _journal.Entries.Count;

        NvidiaHistory.ClearProfileChanges(_journal, _time).ShouldBe(3);

        Revertible(NvA).ShouldBe(0);
        Revertible(NvB).ShouldBe(0);
        Revertible(Power).ShouldBe(1);                                    // non-NVIDIA changes are untouched
        JournalQueries.TweaksWithRevertibleChanges(_journal.Entries).ShouldBe([Power]);

        var added = _journal.Entries.Skip(before).ToList();
        added.Count.ShouldBe(5);
        added.Select(e => e.BatchId).Distinct().ShouldHaveSingleItem();   // a batch of its own
        added[0].Kind.ShouldBe(JournalKind.BatchStarted);
        added[0].Detail.ShouldBe(NvidiaHistory.ClearedDetail);
        added[^1].Kind.ShouldBe(JournalKind.BatchCompleted);
        added.ShouldAllBe(e => e.At == Now);
        var reverted = added.Where(e => e.Kind == JournalKind.Reverted).ToList();
        reverted.Count.ShouldBe(3);
        reverted.ShouldContain(e => e.TweakId == NvA && e.ActionIndex == 0 && e.Detail == b1.ToString("D"));
        reverted.ShouldContain(e => e.TweakId == NvA && e.ActionIndex == 0 && e.Detail == b2.ToString("D"));
        reverted.ShouldContain(e => e.TweakId == NvB && e.ActionIndex == 1 && e.Detail == b2.ToString("D"));
        reverted.ShouldAllBe(e => e.Target == JournalEntry.MachineTarget && e.Snapshot == null);
        JournalQueries.IncompleteBatches(_journal.Entries).ShouldBeEmpty();
    }

    [Fact]
    public void Clear_with_nothing_writes_nothing()
    {
        Before(Guid.NewGuid(), Power, 0, Now.AddDays(-1));
        var undone = Guid.NewGuid();
        Before(undone, NvA, 0, Now.AddDays(-1));
        _journal.Append(new JournalEntry(Guid.NewGuid(), Now, JournalKind.Reverted, NvA, JournalEntry.MachineTarget, 0, null, undone.ToString("D")));
        var before = _journal.Entries.Count;

        NvidiaHistory.ClearProfileChanges(_journal, _time).ShouldBe(0);
        _journal.Entries.Count.ShouldBe(before);

        NvidiaHistory.ClearProfileChanges(new MemoryJournal(), _time).ShouldBe(0);
    }

    [Fact]
    public void Clearing_twice_clears_nothing_the_second_time()
    {
        Before(Guid.NewGuid(), NvA, 0, Now.AddDays(-1));
        NvidiaHistory.ClearProfileChanges(_journal, _time).ShouldBe(1);
        var count = _journal.Entries.Count;
        NvidiaHistory.ClearProfileChanges(_journal, _time).ShouldBe(0);
        _journal.Entries.Count.ShouldBe(count);
    }

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
