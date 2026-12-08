using ApexRig.Core.Catalog;
using ApexRig.Core.Engine;
using ApexRig.Core.Journal;
using ApexRig.Core.Platform;
using ApexRig.Core.Tests.Fakes;
using static ApexRig.Core.Tests.Fakes.TweakBuilder;

namespace ApexRig.Core.Tests.Engine;

public class BatchExecutorTests
{
    internal const string P = @"SOFTWARE\ApexRigTest";
    internal static readonly InteractiveUser User = new("S-1-5-21-9", "PC\\me", 1);

    internal readonly FakeRegistry Reg = new();
    internal readonly FakeServices Svc = new();
    internal readonly MemoryJournal Journal = new();
    internal readonly FakeRestorePoints Rp = new();
    internal readonly FakeShell Shell = new();

    internal ActionDispatcher Handler => new(Reg, Svc, new FakeTasks());
    internal BatchExecutor Exec() => new(Handler, Journal, Rp, Shell, User, TimeProvider.System);

    internal BatchPlan Plan(TweakCatalog c, params (string id, ChangeKind k)[] items)
    {
        var set = new ChangeSet();
        foreach (var (id, k) in items) set.Set(id, k);
        var status = new StateDetector(Handler, new FakeWindowsInfo(), new FakeConditions(), User).DetectAll(c);
        return new BatchPlanner(c, status).Plan(set);
    }

    private IEnumerable<JournalKind> Kinds => Journal.Entries.Select(e => e.Kind);

    [Fact]
    public void Applies_and_journals_before_then_applied()
    {
        var c = TweakBuilder.Catalog(Safe("a.a"));
        var r = Exec().Execute(Plan(c, ("a.a", ChangeKind.Apply)), RestorePointChoice.Default);
        r.Outcome.ShouldBe(BatchOutcome.Completed);
        r.Items.Single().Outcome.ShouldBe(ItemOutcome.Applied);
        Reg.Read(RegHive.Machine, P, "a.a").ShouldNotBeNull();
        Kinds.ShouldBe([JournalKind.BatchStarted, JournalKind.RestorePoint, JournalKind.Before, JournalKind.Applied, JournalKind.BatchCompleted]);
        Journal.Entries.ShouldAllBe(e => e.BatchId == r.BatchId);
    }

    [Fact]
    public void Writes_Before_prior_to_apply()
    {
        Reg.WriteFault = (_, _, _) => new UnauthorizedAccessException("denied");
        var c = TweakBuilder.Catalog(Safe("a.a"));
        var r = Exec().Execute(Plan(c, ("a.a", ChangeKind.Apply)), RestorePointChoice.Default);
        r.Items.Single().Outcome.ShouldBe(ItemOutcome.Failed);
        r.Items.Single().Error!.ShouldContain("denied");
        r.Outcome.ShouldBe(BatchOutcome.CompletedWithErrors);
        Kinds.ShouldBe([JournalKind.BatchStarted, JournalKind.RestorePoint, JournalKind.Before, JournalKind.Failed, JournalKind.BatchCompleted]);
    }

    [Fact]
    public void Failed_later_step_rolls_back_earlier_steps()
    {
        Reg.WriteFault = (_, _, name) => name == "second" ? new IOException("locked") : null;
        var c = TweakBuilder.Catalog(Safe("a.a").WithActions(
            new RegistrySetAction(RegHive.Machine, P, "first", new RegistryValue(RegKind.DWord, 1u), null),
            new RegistrySetAction(RegHive.Machine, P, "second", new RegistryValue(RegKind.DWord, 1u), null)));
        var r = Exec().Execute(Plan(c, ("a.a", ChangeKind.Apply)), RestorePointChoice.Default);
        r.Items.Single().Outcome.ShouldBe(ItemOutcome.Failed);
        Reg.Read(RegHive.Machine, P, "first").ShouldBeNull();
        Kinds.ShouldBe([JournalKind.BatchStarted, JournalKind.RestorePoint, JournalKind.Before, JournalKind.Before, JournalKind.Failed,
            JournalKind.Reverted, JournalKind.Reverted, JournalKind.BatchCompleted]);
        ApexRig.Core.Journal.JournalQueries.RevertibleBefores(Journal.Entries, "a.a").ShouldBeEmpty();   // rolled back = closed
    }

    [Fact]
    public void User_hive_before_entry_targets_user_sid()
    {
        var c = TweakBuilder.Catalog(Safe("u.u").WithActions(Reg("n", RegHive.User)));
        Exec().Execute(Plan(c, ("u.u", ChangeKind.Apply)), RestorePointChoice.Default);
        Journal.Entries.Single(e => e.Kind == JournalKind.Before).Target.ShouldBe(User.Sid);
    }

    [Fact]
    public void Critical_blocked_when_rate_limited()
    {
        Rp.DefaultOutcome = RestorePointOutcome.RateLimited;
        var c = TweakBuilder.Catalog(Critical("c.c"));
        var r = Exec().Execute(Plan(c, ("c.c", ChangeKind.Apply)), RestorePointChoice.Default);
        r.Outcome.ShouldBe(BatchOutcome.BlockedNoRestorePoint);
        r.RestorePoint.Outcome.ShouldBe(RestorePointOutcome.RateLimited);
        r.Items.ShouldBeEmpty();
        Reg.Read(RegHive.Machine, P, "c.c").ShouldBeNull();
        Kinds.ShouldBe([JournalKind.BatchStarted, JournalKind.RestorePoint, JournalKind.BatchCompleted]);
    }

    [Fact]
    public void Advanced_continues_when_rate_limited_and_reports_it()
    {
        Rp.DefaultOutcome = RestorePointOutcome.RateLimited;
        var c = TweakBuilder.Catalog(Advanced("a.a"));
        var r = Exec().Execute(Plan(c, ("a.a", ChangeKind.Apply)), RestorePointChoice.Default);
        r.Outcome.ShouldBe(BatchOutcome.Completed);
        r.RestorePoint.Outcome.ShouldBe(RestorePointOutcome.RateLimited);
        r.Items.Single().Outcome.ShouldBe(ItemOutcome.Applied);
    }

    [Fact]
    public void Restore_point_exception_is_reported_as_Failed_not_thrown()
    {
        Rp.ThrowOnCreate = true;
        var c = TweakBuilder.Catalog(Critical("c.c"));
        var r = Exec().Execute(Plan(c, ("c.c", ChangeKind.Apply)), RestorePointChoice.Default);
        r.RestorePoint.Outcome.ShouldBe(RestorePointOutcome.Failed);
        r.Outcome.ShouldBe(BatchOutcome.BlockedNoRestorePoint);
    }

    [Fact]
    public void OwnBackup_allows_critical_and_journals_acknowledgement()
    {
        Rp.DefaultOutcome = RestorePointOutcome.Disabled;
        var c = TweakBuilder.Catalog(Critical("c.c"));
        var r = Exec().Execute(Plan(c, ("c.c", ChangeKind.Apply)), RestorePointChoice.OwnBackup);
        r.Outcome.ShouldBe(BatchOutcome.Completed);
        Kinds.ShouldContain(JournalKind.OwnBackupAcknowledged);
        Reg.Read(RegHive.Machine, P, "c.c").ShouldNotBeNull();
    }

    [Fact]
    public void LiftLimitOnce_sets_zero_then_restores_original_even_if_create_throws()
    {
        Rp.Frequency = 1440;
        Rp.ThrowOnCreate = true;
        var c = TweakBuilder.Catalog(Critical("c.c"));
        Exec().Execute(Plan(c, ("c.c", ChangeKind.Apply)), RestorePointChoice.LiftLimitOnce);
        Rp.Calls.ShouldBe(["setFreq(0)", "create(freq=0)", "setFreq(1440)"]);
        var before = Journal.Entries.First(e => e.Kind == JournalKind.Before);
        before.TweakId.ShouldBeNull();
        before.Detail.ShouldBe("SystemRestorePointCreationFrequency");
    }

    [Fact]
    public void LiftLimitOnce_restores_absent_frequency()
    {
        Rp.Frequency = null;
        var c = TweakBuilder.Catalog(Critical("c.c"));
        var r = Exec().Execute(Plan(c, ("c.c", ChangeKind.Apply)), RestorePointChoice.LiftLimitOnce);
        r.RestorePoint.Outcome.ShouldBe(RestorePointOutcome.Created);
        Rp.Calls.ShouldBe(["setFreq(0)", "create(freq=0)", "setFreq(absent)"]);
    }

    [Fact]
    public void EnableSystemRestore_calls_enable_before_create()
    {
        Rp.DefaultOutcome = RestorePointOutcome.Disabled;
        var c = TweakBuilder.Catalog(Critical("c.c"));
        var r = Exec().Execute(Plan(c, ("c.c", ChangeKind.Apply)), RestorePointChoice.EnableSystemRestore);
        Rp.Calls[0].ShouldBe("enable");
        r.Outcome.ShouldBe(BatchOutcome.Completed);
    }

    [Fact]
    public void Missing_target_item_skipped_rest_continue()
    {
        var c = TweakBuilder.Catalog(
            Safe("gone.gone").WithActions(new ServiceStartAction("Gone", ServiceStart.Disabled, ServiceStart.Manual, false)),
            Safe("ok.ok"));
        // Build the plan as if the service existed, then remove it before executing (removed between detect and apply).
        Svc.StartTypes["Gone"] = ServiceStart.Manual;
        var plan = Plan(c, ("gone.gone", ChangeKind.Apply), ("ok.ok", ChangeKind.Apply));
        Svc.StartTypes.Remove("Gone");
        var r = Exec().Execute(plan, RestorePointChoice.Default);
        r.Items.Single(i => i.TweakId == "gone.gone").Outcome.ShouldBe(ItemOutcome.SkippedTargetMissing);
        r.Items.Single(i => i.TweakId == "ok.ok").Outcome.ShouldBe(ItemOutcome.Applied);
        r.Outcome.ShouldBe(BatchOutcome.Completed);
    }

    [Fact]
    public void Failing_tweak_does_not_stop_later_tweaks()
    {
        Reg.WriteFault = (_, _, n) => n == "bad.bad" ? new IOException("locked") : null;
        var c = TweakBuilder.Catalog(Safe("bad.bad"), Safe("ok.ok"));
        var r = Exec().Execute(Plan(c, ("bad.bad", ChangeKind.Apply), ("ok.ok", ChangeKind.Apply)), RestorePointChoice.Default);
        r.Items.Select(i => (i.TweakId, i.Outcome)).ShouldBe([("bad.bad", ItemOutcome.Failed), ("ok.ok", ItemOutcome.Applied)]);
    }

    [Fact]
    public void Revert_restores_journaled_original()
    {
        Reg.Seed(RegHive.Machine, P, "a.a", new RegistryValue(RegKind.String, "orig"));
        var c = TweakBuilder.Catalog(Safe("a.a"));
        Exec().Execute(Plan(c, ("a.a", ChangeKind.Apply)), RestorePointChoice.Default);
        var r = Exec().Execute(Plan(c, ("a.a", ChangeKind.Revert)), RestorePointChoice.Default);
        r.Items.Single().Outcome.ShouldBe(ItemOutcome.Reverted);
        Reg.Read(RegHive.Machine, P, "a.a").ShouldBe(new RegistryValue(RegKind.String, "orig"));
        JournalQueries.RevertibleBefores(Journal.Entries, "a.a").ShouldBeEmpty();
    }

    [Fact]
    public void Revert_without_journal_uses_windows_default()
    {
        var def = new RegistryValue(RegKind.DWord, 5u);
        var c = TweakBuilder.Catalog(Safe("a.a").WithActions(Reg("a.a") with { WindowsDefault = def }));
        Reg.Seed(RegHive.Machine, P, "a.a", new RegistryValue(RegKind.DWord, 1u)); // applied before ApexRig saw it
        var r = Exec().Execute(Plan(c, ("a.a", ChangeKind.Revert)), RestorePointChoice.Default);
        r.Items.Single().Outcome.ShouldBe(ItemOutcome.Reverted);
        Reg.Read(RegHive.Machine, P, "a.a").ShouldBe(def);
        Journal.Entries.Single(e => e.Kind == JournalKind.Reverted).Detail.ShouldBe(JournalEntry.DefaultRevert);
    }

    [Fact]
    public void Explorer_restarted_once_when_restart_is_explorer()
    {
        var c = TweakBuilder.Catalog(Safe("a.a").Restart(RestartKind.Explorer), Safe("b.b").Restart(RestartKind.Explorer));
        var r = Exec().Execute(Plan(c, ("a.a", ChangeKind.Apply), ("b.b", ChangeKind.Apply)), RestorePointChoice.Default);
        Shell.Restarts.ShouldBe(1);
        r.Restart.ShouldBe(RestartKind.Explorer);
    }

    [Fact]
    public void Explorer_not_restarted_when_reboot_needed_anyway()
    {
        var c = TweakBuilder.Catalog(Safe("a.a").Restart(RestartKind.Explorer), Safe("b.b").Restart(RestartKind.Reboot));
        Exec().Execute(Plan(c, ("a.a", ChangeKind.Apply), ("b.b", ChangeKind.Apply)), RestorePointChoice.Default);
        Shell.Restarts.ShouldBe(0);
    }

    [Fact]
    public void Execute_with_blocking_problems_throws()
    {
        var c = TweakBuilder.Catalog(Safe("a.a"));
        var plan = Plan(c, ("zz.zz", ChangeKind.Apply));
        Should.Throw<InvalidOperationException>(() => Exec().Execute(plan, RestorePointChoice.Default));
    }
}

public class RevertServiceTests
{
    private readonly BatchExecutorTests _x = new();

    [Fact]
    public void RevertBatch_after_crash_restores_orphan_befores()
    {
        var original = new RegistryValue(RegKind.DWord, 7u);
        _x.Reg.Seed(RegHive.Machine, BatchExecutorTests.P, "a.a", original);
        var batch = Guid.NewGuid();
        // Simulate a crash: Before written and the value changed, but no Applied/BatchCompleted.
        _x.Journal.Append(new JournalEntry(batch, DateTimeOffset.UtcNow, JournalKind.BatchStarted, null, "machine", null, null, null));
        _x.Journal.Append(new JournalEntry(batch, DateTimeOffset.UtcNow, JournalKind.Before, "a.a", "machine", 0,
            new RegistrySnapshot(RegHive.Machine, BatchExecutorTests.P, "a.a", original), null));
        _x.Reg.Write(RegHive.Machine, BatchExecutorTests.P, "a.a", new RegistryValue(RegKind.DWord, 1u));

        var set = new RevertService(_x.Journal).RevertBatch(batch);
        set.Items.ShouldBe(new Dictionary<string, ChangeKind> { ["a.a"] = ChangeKind.Revert });

        var c = TweakBuilder.Catalog(Safe("a.a"));
        var plan = new BatchPlanner(c, new StateDetector(_x.Handler, new FakeWindowsInfo(), new FakeConditions(), BatchExecutorTests.User).DetectAll(c)).Plan(set);
        _x.Exec().Execute(plan, RestorePointChoice.Default);
        _x.Reg.Read(RegHive.Machine, BatchExecutorTests.P, "a.a").ShouldBe(original);
    }

    [Fact]
    public void RevertAll_covers_all_unreverted_tweaks()
    {
        var c = TweakBuilder.Catalog(Safe("a.a"), Safe("b.b"), Safe("c.c"));
        _x.Exec().Execute(_x.Plan(c, ("a.a", ChangeKind.Apply), ("b.b", ChangeKind.Apply)), RestorePointChoice.Default);
        _x.Exec().Execute(_x.Plan(c, ("c.c", ChangeKind.Apply)), RestorePointChoice.Default);
        _x.Exec().Execute(_x.Plan(c, ("b.b", ChangeKind.Revert)), RestorePointChoice.Default);

        new RevertService(_x.Journal).RevertAll().Items.Keys.OrderBy(k => k).ShouldBe(["a.a", "c.c"]);
    }
}
