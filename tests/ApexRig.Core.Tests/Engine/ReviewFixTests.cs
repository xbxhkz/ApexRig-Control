using ApexRig.Core.Catalog;
using ApexRig.Core.Engine;
using ApexRig.Core.Journal;
using ApexRig.Core.Platform;
using ApexRig.Core.Tests.Fakes;
using static ApexRig.Core.Tests.Fakes.TweakBuilder;

namespace ApexRig.Core.Tests.Engine;

/// <summary>Regression tests for the final-review findings (I1–I5, M3).</summary>
public sealed class ReviewFixTests : IDisposable
{
    private const string P = @"SOFTWARE\ApexRigTest";
    private static readonly InteractiveUser UserA = new("S-1-5-21-A", @"PC\alice", 1);
    private static readonly InteractiveUser UserB = new("S-1-5-21-B", @"PC\bob", 2);

    private readonly FakeRegistry _reg = new();
    private readonly FakeServices _svc = new();
    private readonly MemoryJournal _journal = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("apexrig-rf").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    private ActionDispatcher Handler => new(_reg, _svc, new FakeTasks());
    private BatchExecutor Exec(InteractiveUser? user) => new(Handler, _journal, new FakeRestorePoints(), new FakeShell(), user, TimeProvider.System);

    private BatchPlan Plan(TweakCatalog c, InteractiveUser? user, FakeConditions? cond, params (string id, ChangeKind k)[] items)
    {
        var set = new ChangeSet();
        foreach (var (id, k) in items) set.Set(id, k);
        var status = new StateDetector(Handler, new FakeWindowsInfo(), cond ?? new FakeConditions(), user).DetectAll(c);
        return new BatchPlanner(c, status).Plan(set);
    }

    // I1 — reverts must never be blocked by current applicability or a missing catalog entry.
    [Fact]
    public void Revert_of_now_not_applicable_tweak_is_not_blocked_and_restores()
    {
        var c = TweakBuilder.Catalog(Safe("w.w").Applies(new AppliesTo(26100, null, null, [KnownConditions.HasWifiAdapter])));
        var wifi = new FakeConditions();
        wifi.Set(KnownConditions.HasWifiAdapter, true);
        Exec(UserA).Execute(Plan(c, UserA, wifi, ("w.w", ChangeKind.Apply)), RestorePointChoice.Default);
        _reg.Read(RegHive.Machine, P, "w.w").ShouldNotBeNull();

        var plan = Plan(c, UserA, new FakeConditions() /* adapter removed */, ("w.w", ChangeKind.Revert));
        plan.Blocking.ShouldBeEmpty();
        Exec(UserA).Execute(plan, RestorePointChoice.Default).Items.Single().Outcome.ShouldBe(ItemOutcome.Reverted);
        _reg.Read(RegHive.Machine, P, "w.w").ShouldBeNull();
    }

    [Fact]
    public void Revert_of_id_missing_from_catalog_is_skipped_not_blocking()
    {
        var c = TweakBuilder.Catalog(Safe("a.a"));
        var plan = Plan(c, UserA, null, ("gone.gone", ChangeKind.Revert), ("a.a", ChangeKind.Revert));
        plan.Blocking.ShouldBeEmpty();
        plan.Skipped.Single().TweakId.ShouldBe("gone.gone");
        plan.Changes.Select(x => x.Tweak.Id).ShouldBe(["a.a"]);
    }

    [Fact]
    public void Apply_of_id_missing_from_catalog_is_still_blocking()
    {
        var c = TweakBuilder.Catalog(Safe("a.a"));
        Plan(c, UserA, null, ("gone.gone", ChangeKind.Apply)).Blocking.ShouldNotBeEmpty();
    }

    // I2 — a per-user change must only be restored into the hive it was taken from.
    [Fact]
    public void Revert_by_a_different_signed_in_user_fails_and_keeps_the_journal_entry()
    {
        var c = TweakBuilder.Catalog(Safe("u.u").WithActions(Reg("u.u", RegHive.User)));
        Exec(UserA).Execute(Plan(c, UserA, null, ("u.u", ChangeKind.Apply)), RestorePointChoice.Default);
        var bobValue = new RegistryValue(RegKind.DWord, 9u);
        _reg.Write(RegHive.User, P, "u.u", bobValue); // stands in for Bob's own hive state

        var r = Exec(UserB).Execute(Plan(c, UserB, null, ("u.u", ChangeKind.Revert)), RestorePointChoice.Default);
        r.Items.Single().Outcome.ShouldBe(ItemOutcome.Failed);
        r.Items.Single().Error!.ShouldContain(UserA.Sid);
        _reg.Read(RegHive.User, P, "u.u").ShouldBe(bobValue);
        JournalQueries.RevertibleBefores(_journal.Entries, "u.u").ShouldNotBeEmpty();
    }

    // I3 — the elevated revert path must not write anything the catalog action doesn't name.
    [Fact]
    public void Forged_journal_snapshot_that_does_not_match_the_catalog_action_is_not_restored()
    {
        var c = TweakBuilder.Catalog(Safe("a.a"));
        var batch = Guid.NewGuid();
        _journal.Append(new JournalEntry(batch, DateTimeOffset.UtcNow, JournalKind.Before, "a.a", JournalEntry.MachineTarget, 0,
            new RegistrySnapshot(RegHive.Machine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", "evil",
                new RegistryValue(RegKind.String, @"C:\evil.exe")), null));
        _reg.Seed(RegHive.Machine, P, "a.a", new RegistryValue(RegKind.DWord, 1u));

        var r = Exec(UserA).Execute(Plan(c, UserA, null, ("a.a", ChangeKind.Revert)), RestorePointChoice.Default);
        r.Items.Single().Outcome.ShouldBe(ItemOutcome.Failed);
        _reg.Read(RegHive.Machine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", "evil").ShouldBeNull();
    }

    [Fact]
    public void Forged_snapshot_with_out_of_range_action_index_is_not_restored()
    {
        var c = TweakBuilder.Catalog(Safe("a.a"));
        _journal.Append(new JournalEntry(Guid.NewGuid(), DateTimeOffset.UtcNow, JournalKind.Before, "a.a", JournalEntry.MachineTarget, 7,
            new RegistrySnapshot(RegHive.Machine, P, "a.a", null), null));
        _reg.Seed(RegHive.Machine, P, "a.a", new RegistryValue(RegKind.DWord, 1u));
        Exec(UserA).Execute(Plan(c, UserA, null, ("a.a", ChangeKind.Revert)), RestorePointChoice.Default)
            .Items.Single().Outcome.ShouldBe(ItemOutcome.Failed);
        _reg.Read(RegHive.Machine, P, "a.a").ShouldNotBeNull();
    }

    // I4 — "interrupted" must clear once the interrupted changes have been undone.
    [Fact]
    public void Incomplete_batch_is_no_longer_incomplete_after_its_changes_are_reverted()
    {
        var c = TweakBuilder.Catalog(Safe("a.a"));
        var batch = Guid.NewGuid();
        _journal.Append(new JournalEntry(batch, DateTimeOffset.UtcNow, JournalKind.BatchStarted, null, "machine", null, null, null));
        _journal.Append(new JournalEntry(batch, DateTimeOffset.UtcNow, JournalKind.Before, "a.a", "machine", 0,
            new RegistrySnapshot(RegHive.Machine, P, "a.a", null), null));
        _reg.Seed(RegHive.Machine, P, "a.a", new RegistryValue(RegKind.DWord, 1u));
        JournalQueries.IncompleteBatches(_journal.Entries).ShouldBe([batch]);

        Exec(UserA).Execute(Plan(c, UserA, null, ("a.a", ChangeKind.Revert)), RestorePointChoice.Default);
        JournalQueries.IncompleteBatches(_journal.Entries).ShouldBeEmpty();
    }

    [Fact]
    public void Batch_interrupted_before_any_change_is_not_reported_incomplete()
    {
        _journal.Append(new JournalEntry(Guid.NewGuid(), DateTimeOffset.UtcNow, JournalKind.BatchStarted, null, "machine", null, null, null));
        JournalQueries.IncompleteBatches(_journal.Entries).ShouldBeEmpty();
    }

    // I5 — undoing a "stop now" tweak on an automatic service must bring the service back.
    [Theory]
    [InlineData(ServiceStart.Automatic)]
    [InlineData(ServiceStart.AutomaticDelayed)]
    public void Restoring_an_automatic_service_starts_it(ServiceStart original)
    {
        _svc.StartTypes["Spooler"] = original;
        var a = new ServiceStartAction("Spooler", ServiceStart.Disabled, ServiceStart.Automatic, true);
        var snap = Handler.Capture(a);
        Handler.Apply(a);
        Handler.Restore(snap);
        _svc.Started.ShouldBe(["Spooler"]);
    }

    [Fact]
    public void Restoring_a_manual_service_does_not_start_it()
    {
        _svc.StartTypes["X"] = ServiceStart.Manual;
        var a = new ServiceStartAction("X", ServiceStart.Disabled, ServiceStart.Manual, true);
        var snap = Handler.Capture(a);
        Handler.Apply(a);
        Handler.Restore(snap);
        _svc.Started.ShouldBeEmpty();
    }

    // M3 (re-graded) — a syntactically valid but malformed journal line must not crash startup.
    [Fact]
    public void Valid_json_with_malformed_snapshot_is_counted_corrupt_not_thrown()
    {
        var file = Path.Combine(_dir, "journal.jsonl");
        var j = new FileJournal(file);
        j.Append(new JournalEntry(Guid.NewGuid(), DateTimeOffset.UtcNow, JournalKind.BatchStarted, null, "machine", null, null, null));
        File.AppendAllText(file,
            """{"BatchId":"00000000-0000-0000-0000-000000000001","At":"2026-12-01T00:00:00+00:00","Kind":"Before","TweakId":"a.a","Target":"machine","ActionIndex":0,"Snapshot":{"$t":"reg","Hive":"Machine","Path":"X","Name":"N","Original":{"kind":"Bogus","data":1}},"Detail":null}""" + "\n");
        var r = j.ReadAll();
        r.Entries.Count.ShouldBe(1);
        r.CorruptLinesSkipped.ShouldBe(1);
    }
}
