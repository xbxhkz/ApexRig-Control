using System.Text.Json;
using ApexRig.Core.Catalog;
using ApexRig.Core.Engine;
using ApexRig.Core.Journal;
using ApexRig.Core.Platform;
using ApexRig.Core.Tests.Fakes;
using static ApexRig.Core.Platform.AmdFeature;
using static ApexRig.Core.Tests.Fakes.FakeAmdSettings;
using static ApexRig.Core.Tests.Fakes.TweakBuilder;

namespace ApexRig.Core.Tests.Engine;

public class AmdActionTests
{
    private readonly FakeAmdSettings _amd = new();
    private readonly FakeAmdProfiles _profiles = new();
    private ActionDispatcher H => new(new FakeRegistry(), new FakeServices(), new FakeTasks(), NoPowerAccess.Instance, NoNvidia.Instance, _amd, _profiles);

    private (TweakCatalog Catalog, BatchExecutor Exec) World(params TweakAction[] actions)
    {
        var c = TweakBuilder.Catalog(Safe("amd.test").WithActions(actions));
        return (c, new BatchExecutor(H, new MemoryJournal(), new FakeRestorePoints(), new FakeShell(), null, TimeProvider.System));
    }

    private BatchPlan Plan(TweakCatalog c, ChangeKind k)
    {
        var set = new ChangeSet();
        set.Set("amd.test", k);
        return new BatchPlanner(c, new StateDetector(H, new FakeWindowsInfo(), new FakeConditions(), null).DetectAll(c)).Plan(set);
    }

    private ItemOutcome Run(TweakCatalog c, BatchExecutor exec, ChangeKind k) =>
        exec.Execute(Plan(c, k), RestorePointChoice.Default).Items.Single().Outcome;

    [Fact]
    public void Feature_apply_and_revert_exact()
    {
        _amd.State[Chill] = S(Chill, ("enabled", 0), ("minFps", 30), ("maxFps", 60));
        var target = S(Chill, ("enabled", 1), ("minFps", 30), ("maxFps", 144));
        H.Detect(new AmdFeatureAction(target)).ShouldBe(ActionState.NotApplied);
        var (c, exec) = World(new AmdFeatureAction(target));
        Run(c, exec, ChangeKind.Apply).ShouldBe(ItemOutcome.Applied);
        _amd.State[Chill].ShouldBe(target);
        H.Detect(new AmdFeatureAction(target)).ShouldBe(ActionState.Applied);
        Run(c, exec, ChangeKind.Revert).ShouldBe(ItemOutcome.Reverted);
        _amd.State[Chill].ShouldBe(S(Chill, ("enabled", 0), ("minFps", 30), ("maxFps", 60)));
    }

    [Fact]
    public void Linked_feature_restored()
    {
        _amd.State[Chill] = S(Chill, ("enabled", 1), ("minFps", 30), ("maxFps", 144));
        _amd.OnWrite = (fake, s) =>
        {
            if (s.Feature == AntiLag && s.Values["enabled"] == 1)
                fake.State[Chill] = fake.State[Chill] with { Values = new Dictionary<string, int>(fake.State[Chill].Values) { ["enabled"] = 0 } };
        };
        var (c, exec) = World(new AmdFeatureAction(S(AntiLag, ("enabled", 1))));
        Run(c, exec, ChangeKind.Apply).ShouldBe(ItemOutcome.Applied);
        _amd.State[Chill].Values["enabled"].ShouldBe(0);
        Run(c, exec, ChangeKind.Revert).ShouldBe(ItemOutcome.Reverted);
        _amd.State[Chill].Values["enabled"].ShouldBe(1);
        _amd.State[AntiLag].Values["enabled"].ShouldBe(0);
    }

    [Fact]
    public void Undo_all_reverts_linked_features_newest_first()
    {
        // Original: Chill on, Anti-Lag off. The driver turns the other one off whenever one is switched on.
        _amd.State[Chill] = S(Chill, ("enabled", 1), ("minFps", 30), ("maxFps", 144));
        _amd.OnWrite = (fake, s) =>
        {
            var other = s.Feature == AntiLag ? Chill : s.Feature == Chill ? AntiLag : (AmdFeature?)null;
            if (other is { } o && s.Values["enabled"] == 1)
                fake.State[o] = fake.State[o] with { Values = new Dictionary<string, int>(fake.State[o].Values) { ["enabled"] = 0 } };
        };
        var c = TweakBuilder.Catalog(
            Safe("amd.al").WithActions(new AmdFeatureAction(S(AntiLag, ("enabled", 1)))),
            Safe("amd.chill").WithActions(new AmdFeatureAction(S(Chill, ("enabled", 1), ("minFps", 30), ("maxFps", 100)))));
        var journal = new MemoryJournal();
        var exec = new BatchExecutor(H, journal, new FakeRestorePoints(), new FakeShell(), null, TimeProvider.System);
        BatchPlan PlanOf(ChangeSet set) =>
            new BatchPlanner(c, new StateDetector(H, new FakeWindowsInfo(), new FakeConditions(), null).DetectAll(c)).Plan(set);
        void Apply(string id) { var set = new ChangeSet(); set.Set(id, ChangeKind.Apply); exec.Execute(PlanOf(set), RestorePointChoice.Default); }

        Apply("amd.al");      // AL on, Chill off
        Apply("amd.chill");   // Chill on (max 100), AL off
        exec.Execute(PlanOf(new RevertService(journal).RevertAll()), RestorePointChoice.Default);

        _amd.State[AntiLag].Values["enabled"].ShouldBe(0);
        _amd.State[Chill].ShouldBe(S(Chill, ("enabled", 1), ("minFps", 30), ("maxFps", 144)));
    }

    [Fact]
    public void Unsupported_group_member_skipped()
    {
        _amd.Unsupported.Add(Boost);
        var snap = H.Capture(new AmdFeatureAction(S(Chill, ("enabled", 1), ("minFps", 30), ("maxFps", 144)))).ShouldBeOfType<AmdFeatureSnapshot>();
        snap.Group.Select(g => g.Feature).ShouldBe([AntiLag, Chill], ignoreOrder: true);
    }

    [Fact]
    public void Unsupported_target_is_missing() =>
        new Action(() => { _amd.Unsupported.Add(Tessellation); H.Detect(new AmdFeatureAction(S(Tessellation, ("mode", 0), ("level", 1)))).ShouldBe(ActionState.TargetMissing); })();

    [Fact]
    public void Refused_write_rolls_back()
    {
        _amd.OnWrite = (fake, s) => { if (s.Feature == Chill) fake.FailNextWrite = true; };
        var (c, exec) = World(new AmdFeatureAction(S(Chill, ("enabled", 1), ("minFps", 30), ("maxFps", 144))),
            new AmdFeatureAction(S(Tessellation, ("mode", 2), ("level", 8))));
        Run(c, exec, ChangeKind.Apply).ShouldBe(ItemOutcome.Failed);
        _amd.State[Chill].Values["enabled"].ShouldBe(0);
        _amd.State[Tessellation].Values["mode"].ShouldBe(0);
    }

    [Fact]
    public void Create_then_property_revert_removes_profile()
    {
        var (c, exec) = World(new AmdProfileCreateAction("game.exe", "ApexRig: game.exe"), new AmdPropertyAction("ApexRig: game.exe", "AnisoDegree", "16"));
        Run(c, exec, ChangeKind.Apply).ShouldBe(ItemOutcome.Applied);
        _profiles.ProfileFor("game.exe")!.Name.ShouldBe("ApexRig: game.exe");
        _profiles.ReadProperty("ApexRig: game.exe", "AnisoDegree").ShouldBe("16");
        Run(c, exec, ChangeKind.Revert).ShouldBe(ItemOutcome.Reverted);
        _profiles.All.ShouldNotContainKey("ApexRig: game.exe");
    }

    [Fact]
    public void Existing_profile_kept_on_revert()
    {
        _profiles.Add("Game", predefined: true, "game.exe").Properties["AnisoDegree"] = "4";
        var (c, exec) = World(new AmdPropertyAction("Game", "AnisoDegree", "16"));
        Run(c, exec, ChangeKind.Apply).ShouldBe(ItemOutcome.Applied);
        Run(c, exec, ChangeKind.Revert).ShouldBe(ItemOutcome.Reverted);
        _profiles.ReadProperty("Game", "AnisoDegree").ShouldBe("4");
        H.Capture(new AmdProfileCreateAction("game.exe", "Game")).ShouldBe(new AmdProfileCreateSnapshot("Game", true));
    }

    [Fact]
    public void Property_on_missing_profile_is_target_missing() =>
        H.Detect(new AmdPropertyAction("Nope", "AnisoDegree", "16")).ShouldBe(ActionState.TargetMissing);

    [Fact]
    public void Amd_actions_never_at_windows_default()
    {
        H.IsAtDefault(new AmdFeatureAction(S(AntiLag, ("enabled", 1)))).ShouldBeNull();
        H.IsAtDefault(new AmdPropertyAction("Game", "X", "1")).ShouldBeNull();
        H.IsAtDefault(new AmdProfileCreateAction("game.exe", "Game")).ShouldBeNull();
    }

    [Fact]
    public void Snapshots_round_trip_json()
    {
        ActionSnapshot[] all =
        [
            new AmdFeatureSnapshot([S(Chill, ("enabled", 1), ("minFps", 30), ("maxFps", 144)), S(AntiLag, ("enabled", 0))]),
            new AmdProfileCreateSnapshot("ApexRig: game.exe", false),
            new AmdPropertySnapshot("Game", "AnisoDegree", null),
        ];
        foreach (var s in all)
        {
            var json = JsonSerializer.Serialize(s, SnapshotJson.Options);
            var back = JsonSerializer.Deserialize<ActionSnapshot>(json, SnapshotJson.Options).ShouldNotBeNull();
            if (s is AmdFeatureSnapshot f) back.ShouldBeOfType<AmdFeatureSnapshot>().Group.ShouldBe(f.Group);
            else back.ShouldBe(s);
        }
    }
}
