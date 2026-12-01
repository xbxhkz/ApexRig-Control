using ApexRig.Core.Catalog;
using ApexRig.Core.Engine;
using ApexRig.Core.Journal;

namespace ApexRig.Core.Tests.Journal;

public sealed class FileJournalTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("apexrig-j").FullName;
    private string FilePath => Path.Combine(_dir, "journal.jsonl");
    public void Dispose() => Directory.Delete(_dir, true);

    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Append_then_ReadAll_roundtrips_snapshot()
    {
        var j = new FileJournal(FilePath);
        var e = new JournalEntry(Guid.NewGuid(), T0, JournalKind.Before, "a.b", "machine", 0,
            new RegistrySnapshot(RegHive.Machine, @"SOFTWARE\X", "N", new RegistryValue(RegKind.Binary, new byte[] { 1, 2 })), null);
        j.Append(e);
        var r = j.ReadAll();
        r.CorruptLinesSkipped.ShouldBe(0);
        r.Entries.Single().ShouldBe(e);
    }

    [Fact]
    public void Truncated_last_line_is_skipped_and_counted()
    {
        var j = new FileJournal(FilePath);
        j.Append(new JournalEntry(Guid.NewGuid(), T0, JournalKind.BatchStarted, null, "machine", null, null, null));
        j.Append(new JournalEntry(Guid.NewGuid(), T0, JournalKind.BatchCompleted, null, "machine", null, null, null));
        File.AppendAllText(FilePath, "{\"BatchId\":\"");
        var r = j.ReadAll();
        r.Entries.Count.ShouldBe(2);
        r.CorruptLinesSkipped.ShouldBe(1);
    }

    [Fact]
    public void Append_after_truncated_line_starts_on_new_line()
    {
        var j = new FileJournal(FilePath);
        File.WriteAllText(FilePath, "{\"BatchId\":\"");
        j.Append(new JournalEntry(Guid.NewGuid(), T0, JournalKind.BatchStarted, null, "machine", null, null, null));
        var r = j.ReadAll();
        r.Entries.Count.ShouldBe(1);
        r.CorruptLinesSkipped.ShouldBe(1);
    }

    [Fact]
    public void Missing_file_reads_empty()
    {
        var r = new FileJournal(Path.Combine(_dir, "nope.jsonl")).ReadAll();
        r.Entries.ShouldBeEmpty();
        r.CorruptLinesSkipped.ShouldBe(0);
    }
}

public class JournalQueriesTests
{
    private static readonly Guid B1 = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid B2 = Guid.Parse("00000000-0000-0000-0000-000000000002");
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly ActionSnapshot Snap = new TaskSnapshot(@"\T", true);

    private static JournalEntry E(Guid b, int minute, JournalKind k, string? tweak = null, int? idx = null) =>
        new(b, T0.AddMinutes(minute), k, tweak, "machine", idx, k == JournalKind.Before ? Snap : null, null);

    [Fact]
    public void IncompleteBatches_finds_batch_without_completed()
    {
        var all = new[]
        {
            E(B1, 0, JournalKind.BatchStarted), E(B1, 1, JournalKind.Before, "a.b", 0), E(B1, 2, JournalKind.Applied, "a.b"),
            E(B1, 3, JournalKind.BatchCompleted),
            E(B2, 4, JournalKind.BatchStarted), E(B2, 5, JournalKind.Before, "c.d", 0),
        };
        JournalQueries.IncompleteBatches(all).ShouldBe([B2]);
    }

    [Fact]
    public void RevertibleBefores_includes_orphan_before()
    {
        var all = new[] { E(B2, 0, JournalKind.BatchStarted), E(B2, 1, JournalKind.Before, "c.d", 0) };
        JournalQueries.RevertibleBefores(all, "c.d").Single().ActionIndex.ShouldBe(0);
    }

    [Fact]
    public void RevertibleBefores_excludes_reverted()
    {
        var all = new[]
        {
            E(B1, 0, JournalKind.Before, "a.b", 0), E(B1, 1, JournalKind.Before, "a.b", 1),
            E(B1, 2, JournalKind.Applied, "a.b"),
            new JournalEntry(Guid.NewGuid(), T0.AddMinutes(3), JournalKind.Reverted, "a.b", "machine", 0, null, $"{B1}"),
        };
        // Reverted entries reference the batch they undo via Detail; only index 1 remains.
        JournalQueries.RevertibleBefores(all, "a.b").Select(e => e.ActionIndex).ShouldBe([1]);
    }

    [Fact]
    public void RevertibleBefores_newest_first_across_batches()
    {
        var all = new[] { E(B1, 0, JournalKind.Before, "a.b", 0), E(B2, 5, JournalKind.Before, "a.b", 0) };
        JournalQueries.RevertibleBefores(all, "a.b").Select(e => e.BatchId).ShouldBe([B2, B1]);
    }

    [Fact]
    public void Batches_groups_and_orders_newest_first()
    {
        var all = new[]
        {
            E(B1, 0, JournalKind.BatchStarted), E(B1, 1, JournalKind.Before, "a.b", 0), E(B1, 1, JournalKind.Before, "a.b", 1),
            E(B2, 9, JournalKind.BatchStarted), E(B2, 10, JournalKind.Before, "c.d", 0),
        };
        var b = JournalQueries.Batches(all);
        b.Select(x => x.BatchId).ShouldBe([B2, B1]);
        b[1].TweakIds.ShouldBe(["a.b"]);
        b[0].At.ShouldBe(T0.AddMinutes(9));
    }
}
