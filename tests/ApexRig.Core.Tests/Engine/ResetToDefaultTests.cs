using ApexRig.Core.Catalog;
using ApexRig.Core.Engine;
using ApexRig.Core.Journal;
using ApexRig.Core.Platform;
using ApexRig.Core.Tests.Fakes;
using static ApexRig.Core.Tests.Fakes.TweakBuilder;

namespace ApexRig.Core.Tests.Engine;

public class ResetToDefaultTests
{
    private const string P = @"SOFTWARE\ApexRigTest";
    private static readonly InteractiveUser User = new("S-1-5-21-1", @"PC\u", 1);
    private readonly FakeRegistry _reg = new();
    private readonly FakeServices _svc = new();
    private readonly FakeTasks _tasks = new();
    private readonly MemoryJournal _journal = new();

    private ActionDispatcher H => new(_reg, _svc, _tasks);
    private BatchExecutor Exec() => new(H, _journal, new FakeRestorePoints(), new FakeShell(), User, TimeProvider.System);
    private IReadOnlyDictionary<string, TweakStatus> Status(TweakCatalog c, FakeConditions? cond = null) =>
        new StateDetector(H, new FakeWindowsInfo(), cond ?? new FakeConditions(), User).DetectAll(c);

    private BatchPlan Plan(TweakCatalog c, params (string id, ChangeKind k)[] items)
    {
        var set = new ChangeSet();
        foreach (var (id, k) in items) set.Set(id, k);
        return new BatchPlanner(c, Status(c)).Plan(set);
    }

    [Fact]
    public void IsAtDefault_registry_absent_default()
    {
        var a = Reg("n"); // default absent
        H.IsAtDefault(a).ShouldBe(true);
        _reg.Seed(RegHive.Machine, P, "n", new RegistryValue(RegKind.DWord, 0u));
        H.IsAtDefault(a).ShouldBe(false);
    }

    [Fact]
    public void IsAtDefault_service_and_task()
    {
        _svc.StartTypes["S"] = ServiceStart.Manual;
        H.IsAtDefault(new ServiceStartAction("S", ServiceStart.Disabled, ServiceStart.Manual, false)).ShouldBe(true);
        _tasks.Tasks[@"\T"] = false;
        H.IsAtDefault(new ScheduledTaskAction(@"\T", false, true)).ShouldBe(false);
    }

    [Fact]
    public void IsAtDefault_missing_target_null() =>
        H.IsAtDefault(new ServiceStartAction("Gone", ServiceStart.Disabled, ServiceStart.Manual, false)).ShouldBeNull();

    [Fact]
    public void Reset_writes_defaults_even_when_journal_has_other_originals()
    {
        var def = new RegistryValue(RegKind.DWord, 1u);
        var c = TweakBuilder.Catalog(Safe("a.a").WithActions(Reg("a.a") with { Value = new RegistryValue(RegKind.DWord, 0u), WindowsDefault = def }));
        _reg.Seed(RegHive.Machine, P, "a.a", new RegistryValue(RegKind.String, "x")); // some other tool's value
        Exec().Execute(Plan(c, ("a.a", ChangeKind.Apply)), RestorePointChoice.Default);

        var r = Exec().Execute(Plan(c, ("a.a", ChangeKind.ResetToDefault)), RestorePointChoice.Default);
        r.Items.Single().Outcome.ShouldBe(ItemOutcome.Reverted);
        _reg.Read(RegHive.Machine, P, "a.a").ShouldBe(def);
        _journal.Entries.ShouldContain(e => e.Kind == JournalKind.Applied && e.Detail == "reset-to-default");
    }

    [Fact]
    public void Reset_is_itself_revertible()
    {
        var c = TweakBuilder.Catalog(Safe("a.a"));                // default absent
        var before = new RegistryValue(RegKind.DWord, 7u);
        _reg.Seed(RegHive.Machine, P, "a.a", before);
        Exec().Execute(Plan(c, ("a.a", ChangeKind.ResetToDefault)), RestorePointChoice.Default);
        _reg.Read(RegHive.Machine, P, "a.a").ShouldBeNull();
        Exec().Execute(Plan(c, ("a.a", ChangeKind.Revert)), RestorePointChoice.Default);
        _reg.Read(RegHive.Machine, P, "a.a").ShouldBe(before);
    }

    [Fact]
    public void WindowsDefaults_includes_only_tweaks_off_default()
    {
        var c = TweakBuilder.Catalog(Safe("at.default"), Safe("off.default"), Safe("na.na").Applies(new AppliesTo(99999, null, null, [])));
        _reg.Seed(RegHive.Machine, P, "off.default", new RegistryValue(RegKind.DWord, 1u));
        _reg.Seed(RegHive.Machine, P, "na.na", new RegistryValue(RegKind.DWord, 1u));
        var set = WindowsDefaults.Build(c, Status(c), H);
        set.Items.ShouldBe(new Dictionary<string, ChangeKind> { ["off.default"] = ChangeKind.ResetToDefault });
    }

    [Fact]
    public void Reset_of_not_applicable_is_skipped_not_blocking()
    {
        var c = TweakBuilder.Catalog(Safe("na.na").Applies(new AppliesTo(99999, null, null, [])), Safe("ok.ok"));
        var plan = Plan(c, ("na.na", ChangeKind.ResetToDefault), ("ok.ok", ChangeKind.ResetToDefault));
        plan.Blocking.ShouldBeEmpty();
        plan.Skipped.Select(s => s.TweakId).ShouldBe(["na.na"]);
        plan.Changes.Select(x => x.Tweak.Id).ShouldBe(["ok.ok"]);
    }

    [Fact]
    public void Reset_contributes_tier_and_restart_but_not_breaks()
    {
        var c = TweakBuilder.Catalog(Critical("c.c").Restart(RestartKind.Reboot).Breaks("Boot"));
        var plan = Plan(c, ("c.c", ChangeKind.ResetToDefault));
        plan.HighestTier.ShouldBe(Tier.Critical);
        plan.Restart.ShouldBe(RestartKind.Reboot);
        plan.Breaks.ShouldBeEmpty();
    }

    // Final review #1: undoing a reset batch must restore what the reset replaced, not the pre-ApexRig original.
    [Fact]
    public void Reverting_a_reset_batch_restores_the_value_the_reset_replaced()
    {
        var original = new RegistryValue(RegKind.DWord, 9u);
        var c = TweakBuilder.Catalog(Safe("a.a"));                         // applied value DWord 1, default absent
        _reg.Seed(RegHive.Machine, P, "a.a", original);
        Exec().Execute(Plan(c, ("a.a", ChangeKind.Apply)), RestorePointChoice.Default);
        var applied = _reg.Read(RegHive.Machine, P, "a.a");
        var reset = Exec().Execute(Plan(c, ("a.a", ChangeKind.ResetToDefault)), RestorePointChoice.Default);
        _reg.Read(RegHive.Machine, P, "a.a").ShouldBeNull();

        var set = new RevertService(_journal).RevertBatch(reset.BatchId);
        Exec().Execute(new BatchPlanner(c, Status(c)).Plan(set), RestorePointChoice.Default);
        _reg.Read(RegHive.Machine, P, "a.a").ShouldBe(applied);

        // Revert all still takes it all the way back to the original.
        Exec().Execute(new BatchPlanner(c, Status(c)).Plan(new RevertService(_journal).RevertAll()), RestorePointChoice.Default);
        _reg.Read(RegHive.Machine, P, "a.a").ShouldBe(original);
    }
}
