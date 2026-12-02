using System.Text.Json;
using ApexRig.Core.Catalog;
using ApexRig.Core.Engine;
using ApexRig.Core.Journal;
using ApexRig.Core.Platform;
using ApexRig.Core.Tests.Fakes;
using static ApexRig.Core.Tests.Fakes.TweakBuilder;

namespace ApexRig.Core.Tests.Engine;

public class PowerActionTests
{
    private static readonly Guid Sub = Guid.Parse("2a737441-1930-4402-8d77-b2bebba308a3");
    private static readonly Guid Set = Guid.Parse("48e6b7a6-50f5-4782-a5d4-53bb8f07e226");
    private readonly FakePower _power = new();
    private ActionDispatcher H => new(new FakeRegistry(), new FakeServices(), new FakeTasks(), _power);

    private static PowerSettingAction Usb(Guid? scheme = null) => new(scheme, Sub, Set, 0, 0, 1, 1);

    public PowerActionTests()
    {
        _power.Values[(FakePower.Balanced, Sub, Set)] = (1, 1);
        _power.Values[(FakePower.HighPerformance, Sub, Set)] = (1, 1);
    }

    [Fact]
    public void Detect_applied_when_ac_and_dc_match()
    {
        H.Detect(Usb()).ShouldBe(ActionState.NotApplied);
        _power.Values[(FakePower.Balanced, Sub, Set)] = (0, 0);
        H.Detect(Usb()).ShouldBe(ActionState.Applied);
        _power.Values[(FakePower.Balanced, Sub, Set)] = (0, 1);
        H.Detect(Usb()).ShouldBe(ActionState.NotApplied);
    }

    [Fact]
    public void Null_scheme_resolves_to_active_at_capture()
    {
        _power.Active = FakePower.HighPerformance;
        var snap = (PowerSnapshot)H.Capture(Usb());
        snap.Scheme.ShouldBe(FakePower.HighPerformance);
        H.Apply(Usb());
        _power.Values[(FakePower.HighPerformance, Sub, Set)].ShouldBe((0u, 0u));
        _power.Values[(FakePower.Balanced, Sub, Set)].ShouldBe((1u, 1u));
    }

    [Fact]
    public void Restore_writes_snapshot_scheme_even_after_active_changes()
    {
        var snap = H.Capture(Usb());   // Balanced active
        H.Apply(Usb());
        _power.Active = FakePower.HighPerformance;
        H.Restore(snap);
        _power.Values[(FakePower.Balanced, Sub, Set)].ShouldBe((1u, 1u));
    }

    [Fact]
    public void Missing_setting_is_TargetMissing()
    {
        H.Detect(new PowerSettingAction(null, Sub, Guid.NewGuid(), 0, 0, 1, 1)).ShouldBe(ActionState.TargetMissing);
        H.Detect(Usb(Guid.NewGuid())).ShouldBe(ActionState.TargetMissing);
    }

    [Fact]
    public void ApplyDefault_writes_defaults_and_IsAtDefault_reads_them()
    {
        _power.Values[(FakePower.Balanced, Sub, Set)] = (0, 0);
        H.IsAtDefault(Usb()).ShouldBe(false);
        H.ApplyDefault(Usb());
        _power.Values[(FakePower.Balanced, Sub, Set)].ShouldBe((1u, 1u));
        H.IsAtDefault(Usb()).ShouldBe(true);
    }

    [Fact]
    public void Dispatcher_without_power_access_reports_TargetMissing() =>
        new ActionDispatcher(new FakeRegistry(), new FakeServices(), new FakeTasks()).Detect(Usb()).ShouldBe(ActionState.TargetMissing);

    [Fact]
    public void Snapshot_json_roundtrip()
    {
        ActionSnapshot s = new PowerSnapshot(FakePower.Balanced, Sub, Set, 3, 4);
        JsonSerializer.Deserialize<ActionSnapshot>(JsonSerializer.Serialize(s, SnapshotJson.Options), SnapshotJson.Options).ShouldBe(s);
    }

    [Fact]
    public void Executor_rejects_power_snapshot_for_other_setting()
    {
        var c = TweakBuilder.Catalog(Safe("power.usb").WithActions(Usb()));
        var journal = new MemoryJournal();
        journal.Append(new JournalEntry(Guid.NewGuid(), DateTimeOffset.UtcNow, JournalKind.Before, "power.usb", JournalEntry.MachineTarget, 0,
            new PowerSnapshot(FakePower.Balanced, Sub, Guid.NewGuid(), 9, 9), null));
        var status = new StateDetector(H, new FakeWindowsInfo(), new FakeConditions(), null).DetectAll(c);
        var set = new ChangeSet();
        set.Set("power.usb", ChangeKind.Revert);
        var r = new BatchExecutor(H, journal, new FakeRestorePoints(), new FakeShell(), null, TimeProvider.System)
            .Execute(new BatchPlanner(c, status).Plan(set), RestorePointChoice.Default);
        r.Items.Single().Outcome.ShouldBe(ItemOutcome.Failed);
    }

    [Fact]
    public void Loader_parses_powercfg_setting_active_and_guid()
    {
        var yaml = "- id: power.x\n  title: T\n  category: Power\n  tier: safe\n  evidence: cosmetic\n  reversibility: exact\n" +
                   "  description: d\n  implications: i\n  actions:\n" +
                   $"    - powercfg.setting: {{ scheme: active, subgroup: '{Sub}', setting: '{Set}', ac: 0, dc: 2, default: {{ ac: 1, dc: 1 }} }}\n" +
                   $"    - powercfg.setting: {{ scheme: '{FakePower.Balanced}', subgroup: '{Sub}', setting: '{Set}', ac: 0, dc: 0, default: {{ ac: 1, dc: 1 }} }}\n";
        var a = CatalogLoader.LoadFromYaml([("p.yaml", yaml)]).Find("power.x")!.Actions;
        a[0].ShouldBe(new PowerSettingAction(null, Sub, Set, 0, 2, 1, 1));
        a[1].ShouldBe(new PowerSettingAction(FakePower.Balanced, Sub, Set, 0, 0, 1, 1));
    }

    [Fact]
    public void Validator_rejects_noop_power_action() =>
        CatalogValidator.Validate(TweakBuilder.Catalog(Safe("p.p").WithActions(new PowerSettingAction(null, Sub, Set, 1, 1, 1, 1))), KnownConditions.All)
            .Select(e => e.Rule).ShouldContain("default-differs");
}
