using System.Text.Json;
using ApexRig.Core.Catalog;
using ApexRig.Core.Engine;
using ApexRig.Core.Journal;
using ApexRig.Core.Platform;
using ApexRig.Core.Tests.Fakes;
using static ApexRig.Core.Tests.Fakes.TweakBuilder;

namespace ApexRig.Core.Tests.Engine;

public class NvidiaActionTests
{
    private const uint Frl = 0x10835002;
    private const string G = FakeNvidia.Global;
    private readonly FakeNvidia _nv = new();
    private ActionDispatcher H => new(new FakeRegistry(), new FakeServices(), new FakeTasks(), NoPowerAccess.Instance, _nv);

    private static NvidiaSettingAction Frl60(string profile = G) => new(profile, Frl, 60);

    private (TweakCatalog Catalog, MemoryJournal Journal, BatchExecutor Exec) World(TweakAction action)
    {
        var c = TweakBuilder.Catalog(Safe("nvidia.test").WithActions(action));
        var j = new MemoryJournal();
        return (c, j, new BatchExecutor(H, j, new FakeRestorePoints(), new FakeShell(), null, TimeProvider.System));
    }

    private BatchPlan Plan(TweakCatalog c, ChangeKind k)
    {
        var set = new ChangeSet();
        set.Set("nvidia.test", k);
        return new BatchPlanner(c, new StateDetector(H, new FakeWindowsInfo(), new FakeConditions(), null).DetectAll(c)).Plan(set);
    }

    [Fact]
    public void Detect_applied_when_set_to_value()
    {
        H.Detect(Frl60()).ShouldBe(ActionState.NotApplied);
        _nv.Write(G, Frl, 30);
        H.Detect(Frl60()).ShouldBe(ActionState.NotApplied);
        _nv.Write(G, Frl, 60);
        H.Detect(Frl60()).ShouldBe(ActionState.Applied);
        H.Detect(Frl60("No Such Game")).ShouldBe(ActionState.TargetMissing);
    }

    [Fact]
    public void Revert_of_previously_unset_setting_deletes_it()
    {
        var (c, j, exec) = World(Frl60());
        exec.Execute(Plan(c, ChangeKind.Apply), RestorePointChoice.Default).Items.Single().Outcome.ShouldBe(ItemOutcome.Applied);
        _nv.Read(G, Frl).ShouldBe((60u, true));

        exec.Execute(Plan(c, ChangeKind.Revert), RestorePointChoice.Default).Items.Single().Outcome.ShouldBe(ItemOutcome.Reverted);
        _nv.Read(G, Frl).ShouldBe((null, false));
        _nv.Calls.ShouldContain($"unset {G} 0x{Frl:X8}");
        _nv.Calls.ShouldNotContain(c2 => c2.StartsWith("write") && c2.EndsWith("=0"));
    }

    [Fact]
    public void Revert_of_previously_set_setting_restores_value()
    {
        _nv.Write(G, Frl, 30);
        var (c, _, exec) = World(Frl60());
        exec.Execute(Plan(c, ChangeKind.Apply), RestorePointChoice.Default);
        exec.Execute(Plan(c, ChangeKind.Revert), RestorePointChoice.Default);
        _nv.Read(G, Frl).ShouldBe((30u, true));
    }

    [Fact]
    public void Revert_on_removed_profile_is_skipped_not_failed()
    {
        var (c, _, exec) = World(Frl60("Cyberpunk 2077"));
        exec.Execute(Plan(c, ChangeKind.Apply), RestorePointChoice.Default);
        _nv.Values.Remove("Cyberpunk 2077");
        exec.Execute(Plan(c, ChangeKind.Revert), RestorePointChoice.Default).Items.Single().Outcome.ShouldBe(ItemOutcome.SkippedTargetMissing);
    }

    [Theory]
    [InlineData("base profile", Frl)]
    [InlineData("Other Game", Frl)]
    [InlineData(G, 0x12345678u)]
    public void Executor_rejects_snapshot_for_other_profile_or_setting(string profile, uint id)
    {
        var (c, j, exec) = World(Frl60());
        j.Append(new JournalEntry(Guid.NewGuid(), DateTimeOffset.UtcNow, JournalKind.Before, "nvidia.test", JournalEntry.MachineTarget, 0,
            new NvidiaSnapshot(profile, id, 5), null));
        _nv.Values["Other Game"] = [];
        _nv.Values["base profile"] = [];
        exec.Execute(Plan(c, ChangeKind.Revert), RestorePointChoice.Default).Items.Single().Outcome.ShouldBe(ItemOutcome.Failed);
        _nv.Calls.ShouldBeEmpty();
    }

    [Fact]
    public void Windows_defaults_skip_nvidia()
    {
        _nv.Write(G, Frl, 30);
        var c = TweakBuilder.Catalog(Safe("nvidia.test").WithActions(Frl60()));
        var status = new StateDetector(H, new FakeWindowsInfo(), new FakeConditions(), null).DetectAll(c);
        WindowsDefaults.Build(c, status, H).Items.ShouldBeEmpty();
        H.IsAtDefault(Frl60()).ShouldBeNull();
    }

    [Fact]
    public void Reset_on_predefined_game_setting_is_applied_when_user_value_is_gone()
    {
        // Review I3: NVIDIA's predefined value is not a user change, so "reset to driver default" is already done.
        _nv.Predefined["Cyberpunk 2077"] = new() { [Frl] = 90 };
        H.Detect(new NvidiaUnsetAction("Cyberpunk 2077", Frl)).ShouldBe(ActionState.Applied);
        _nv.Write("Cyberpunk 2077", Frl, 60);
        H.Detect(new NvidiaUnsetAction("Cyberpunk 2077", Frl)).ShouldBe(ActionState.NotApplied);
        H.Detect(new NvidiaSettingAction("Cyberpunk 2077", Frl, 60)).ShouldBe(ActionState.Applied);
    }

    [Fact]
    public void Revert_on_predefined_setting_deletes_user_value_so_nvidia_value_returns()
    {
        _nv.Predefined["Cyberpunk 2077"] = new() { [Frl] = 90 };
        var (c, _, exec) = World(Frl60("Cyberpunk 2077"));
        exec.Execute(Plan(c, ChangeKind.Apply), RestorePointChoice.Default);
        _nv.Read("Cyberpunk 2077", Frl).ShouldBe((60u, true));
        exec.Execute(Plan(c, ChangeKind.Revert), RestorePointChoice.Default);
        _nv.Read("Cyberpunk 2077", Frl).ShouldBe((90u, false));
    }

    [Fact]
    public void Snapshot_json_roundtrip()
    {
        foreach (var s in new ActionSnapshot[] { new NvidiaSnapshot("Pokémon™ \"x\"", Frl, null), new NvidiaSnapshot(G, Frl, 30) })
            JsonSerializer.Deserialize<ActionSnapshot>(JsonSerializer.Serialize(s, SnapshotJson.Options), SnapshotJson.Options).ShouldBe(s);
    }

    [Fact]
    public void Dispatcher_without_nvidia_reports_target_missing() =>
        new ActionDispatcher(new FakeRegistry(), new FakeServices(), new FakeTasks()).Detect(Frl60()).ShouldBe(ActionState.TargetMissing);
}
