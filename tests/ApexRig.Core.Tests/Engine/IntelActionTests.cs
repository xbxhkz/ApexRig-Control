using System.Text.Json;
using ApexRig.Core.Catalog;
using ApexRig.Core.Engine;
using ApexRig.Core.Journal;
using ApexRig.Core.Platform;
using ApexRig.Core.Tests.Fakes;
using static ApexRig.Core.Platform.IntelFeature;
using static ApexRig.Core.Tests.Fakes.TweakBuilder;

namespace ApexRig.Core.Tests.Engine;

public class IntelActionTests
{
    private readonly FakeIntelSettings _intel = new();
    private ActionDispatcher H => new(new FakeRegistry(), new FakeServices(), new FakeTasks(), NoPowerAccess.Instance, NoNvidia.Instance,
        NoAmdSettings.Instance, NoAmdProfiles.Instance, _intel);

    private (TweakCatalog Catalog, BatchExecutor Exec) World(params TweakAction[] actions)
    {
        var c = TweakBuilder.Catalog(Safe("intel.test").WithActions(actions));
        return (c, new BatchExecutor(H, new MemoryJournal(), new FakeRestorePoints(), new FakeShell(), null, TimeProvider.System));
    }

    private BatchPlan Plan(TweakCatalog c, ChangeKind k)
    {
        var set = new ChangeSet();
        set.Set("intel.test", k);
        return new BatchPlanner(c, new StateDetector(H, new FakeWindowsInfo(), new FakeConditions(), null).DetectAll(c)).Plan(set);
    }

    private ItemOutcome Run(TweakCatalog c, BatchExecutor exec, ChangeKind k) =>
        exec.Execute(Plan(c, k), RestorePointChoice.Default).Items.Single().Outcome;

    [Fact]
    public void Global_feature_apply_and_revert_exact()
    {
        _intel.Global[SharpeningFilter] = 20;
        var a = new IntelFeatureAction(SharpeningFilter, null, 60);
        H.Detect(a).ShouldBe(ActionState.NotApplied);
        var (c, exec) = World(a);
        Run(c, exec, ChangeKind.Apply).ShouldBe(ItemOutcome.Applied);
        _intel.Global[SharpeningFilter].ShouldBe(60);
        H.Detect(a).ShouldBe(ActionState.Applied);
        Run(c, exec, ChangeKind.Revert).ShouldBe(ItemOutcome.Reverted);
        _intel.Global[SharpeningFilter].ShouldBe(20);
    }

    [Fact]
    public void Per_app_feature_reverts_at_app_scope()
    {
        _intel.Global[Anisotropic] = 2;
        var (c, exec) = World(new IntelFeatureAction(Anisotropic, "game.exe", 16));
        Run(c, exec, ChangeKind.Apply).ShouldBe(ItemOutcome.Applied);
        _intel.PerApp["game.exe"][Anisotropic].ShouldBe(16);
        _intel.Global[Anisotropic].ShouldBe(2);
        Run(c, exec, ChangeKind.Revert).ShouldBe(ItemOutcome.Reverted);
        _intel.PerApp["game.exe"][Anisotropic].ShouldBe(2);
        _intel.Global[Anisotropic].ShouldBe(2);
    }

    [Fact]
    public void Unsupported_feature_is_target_missing()
    {
        _intel.Unsupported.Add(FrameGeneration);
        H.Detect(new IntelFeatureAction(FrameGeneration, null, 1)).ShouldBe(ActionState.TargetMissing);
    }

    [Fact]
    public void Conflicting_feature_restored()
    {
        _intel.Info[EnduranceGaming] = _intel.Info[EnduranceGaming] with { Conflicts = [FrameLimit, FramePacing] };
        _intel.Unsupported.Add(FramePacing);
        _intel.Global[FrameLimit] = 144;
        _intel.OnWrite = (fake, f, app, v) => { if (f == EnduranceGaming && v != 0) fake.Global[FrameLimit] = 0; };
        var (c, exec) = World(new IntelFeatureAction(EnduranceGaming, null, 1));
        Run(c, exec, ChangeKind.Apply).ShouldBe(ItemOutcome.Applied);
        _intel.Global[FrameLimit].ShouldBe(0);
        Run(c, exec, ChangeKind.Revert).ShouldBe(ItemOutcome.Reverted);
        _intel.Global[FrameLimit].ShouldBe(144);
        _intel.Global[EnduranceGaming].ShouldBe(0);
        _intel.Calls.Last().ShouldBe("write EnduranceGaming  0");   // the target goes last
    }

    [Fact]
    public void Refused_write_rolls_back()
    {
        _intel.Global[Cmaa] = 0;
        _intel.Global[LowLatency] = 0;
        _intel.OnWrite = (fake, f, app, v) => { if (f == Cmaa) fake.FailNextWrite = true; };
        var (c, exec) = World(new IntelFeatureAction(Cmaa, null, 1), new IntelFeatureAction(LowLatency, null, 1));
        Run(c, exec, ChangeKind.Apply).ShouldBe(ItemOutcome.Failed);
        _intel.Global[Cmaa].ShouldBe(0);
        _intel.Global[LowLatency].ShouldBe(0);
    }

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    public void Entry_removed_on_revert_only_when_created_and_removable(bool existed, bool canRemove, bool removed)
    {
        _intel.CanRemoveApp = canRemove;
        if (existed) _intel.PerApp["game.exe"] = new() { [Anisotropic] = 4 };
        var (c, exec) = World(new IntelAppEntryAction("game.exe"), new IntelFeatureAction(Anisotropic, "game.exe", 16));
        Run(c, exec, ChangeKind.Apply).ShouldBe(ItemOutcome.Applied);
        H.Detect(new IntelAppEntryAction("game.exe")).ShouldBe(ActionState.Applied);
        Run(c, exec, ChangeKind.Revert).ShouldBe(ItemOutcome.Reverted);
        _intel.PerApp.ContainsKey("game.exe").ShouldBe(!removed);
        _intel.Calls.Contains("remove game.exe").ShouldBe(removed);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Switch_reverted_only_when_apexrig_turned_it_on(bool wasOn, bool turnedOff)
    {
        _intel.PerAppSwitchOn = wasOn;
        H.Detect(new IntelPerAppSwitchAction()).ShouldBe(wasOn ? ActionState.Applied : ActionState.NotApplied);
        var (c, exec) = World(new IntelPerAppSwitchAction(), new IntelFeatureAction(Cmaa, "game.exe", 1));
        Run(c, exec, ChangeKind.Apply).ShouldBe(ItemOutcome.Applied);
        _intel.PerAppSwitchOn.ShouldBeTrue();
        Run(c, exec, ChangeKind.Revert).ShouldBe(ItemOutcome.Reverted);
        _intel.PerAppSwitchOn.ShouldBe(!turnedOff);
    }

    [Fact]
    public void Never_part_of_windows_defaults()
    {
        H.IsAtDefault(new IntelFeatureAction(Cmaa, null, 1)).ShouldBeNull();
        H.IsAtDefault(new IntelAppEntryAction("game.exe")).ShouldBeNull();
        H.IsAtDefault(new IntelPerAppSwitchAction()).ShouldBeNull();
    }

    [Fact]
    public void Snapshots_round_trip_json()
    {
        ActionSnapshot[] all =
        [
            new IntelFeatureSnapshot("game.exe", [new IntelFeatureValue(FrameLimit, 144), new IntelFeatureValue(EnduranceGaming, 0)]),
            new IntelFeatureSnapshot(null, [new IntelFeatureValue(Cmaa, 1)]),
            new IntelAppEntrySnapshot("game.exe", false),
            new IntelPerAppSwitchSnapshot(true),
        ];
        foreach (var s in all)
        {
            var json = JsonSerializer.Serialize(s, SnapshotJson.Options);
            var back = JsonSerializer.Deserialize<ActionSnapshot>(json, SnapshotJson.Options).ShouldNotBeNull();
            if (s is IntelFeatureSnapshot f)
            {
                var b = back.ShouldBeOfType<IntelFeatureSnapshot>();
                b.App.ShouldBe(f.App);
                b.Group.ShouldBe(f.Group);
            }
            else back.ShouldBe(s);
        }
    }
}
