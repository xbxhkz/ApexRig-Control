using ApexRig.Core.Catalog;
using ApexRig.Core.Engine;
using ApexRig.Core.Platform;
using ApexRig.Core.Tests.Fakes;
using static ApexRig.Core.Tests.Fakes.TweakBuilder;

namespace ApexRig.Core.Tests.Engine;

public class StateDetectorTests
{
    private readonly FakeRegistry _reg = new();
    private readonly FakeServices _svc = new();
    private readonly FakeWindowsInfo _win = new() { Build = 26100, Edition = WindowsEdition.Pro };
    private readonly FakeConditions _cond = new();
    private static readonly InteractiveUser User = new("S-1-5-21-1", "PC\\me", 1);

    private StateDetector Detector(InteractiveUser? user = null, IActionHandler? h = null) =>
        new(h ?? new ActionDispatcher(_reg, _svc, new FakeTasks()), _win, _cond, user ?? User);

    private StateDetector DetectorNoUser() =>
        new(new ActionDispatcher(_reg, _svc, new FakeTasks()), _win, _cond, null);

    [Fact]
    public void Build_below_min_is_NotApplicable_BuildTooOld()
    {
        _win.Build = 22631;
        var s = Detector().Detect(Safe("a.b").Build());
        s.State.ShouldBe(TweakState.NotApplicable);
        s.Reason.ShouldBe(NotApplicableReason.BuildTooOld);
    }

    [Fact]
    public void Build_above_max_is_NotApplicable_BuildTooNew()
    {
        _win.Build = 27000;
        Detector().Detect(Safe("a.b").Applies(new AppliesTo(26100, 26200, null, [])).Build())
            .Reason.ShouldBe(NotApplicableReason.BuildTooNew);
    }

    [Fact]
    public void Edition_not_listed_is_NotApplicable()
    {
        var s = Detector().Detect(Safe("a.b").Applies(new AppliesTo(26100, null, [WindowsEdition.Enterprise], [])).Build());
        s.State.ShouldBe(TweakState.NotApplicable);
        s.Reason.ShouldBe(NotApplicableReason.Edition);
    }

    [Fact]
    public void Requires_false_is_NotApplicable_RequirementUnmet()
    {
        _cond.Set(KnownConditions.HasWifiAdapter, false);
        Detector().Detect(Safe("a.b").Applies(new AppliesTo(26100, null, null, [KnownConditions.HasWifiAdapter])).Build())
            .Reason.ShouldBe(NotApplicableReason.RequirementUnmet);
    }

    [Fact]
    public void User_hive_without_interactive_user_is_NoInteractiveUser()
    {
        var c = TweakBuilder.Catalog(Safe("u.x").WithActions(Reg("n", RegHive.User)), Safe("m.x"));
        var all = DetectorNoUser().DetectAll(c);
        all["u.x"].State.ShouldBe(TweakState.NotApplicable);
        all["u.x"].Reason.ShouldBe(NotApplicableReason.NoInteractiveUser);
        all["m.x"].State.ShouldBe(TweakState.NotApplied);
    }

    [Fact]
    public void All_applied_is_Applied()
    {
        _reg.Seed(RegHive.Machine, @"SOFTWARE\ApexRigTest", "a", new RegistryValue(RegKind.DWord, 1u));
        Detector().Detect(Safe("x.y").WithActions(Reg("a")).Build()).State.ShouldBe(TweakState.Applied);
    }

    [Fact]
    public void Mixed_actions_is_Partial()
    {
        _reg.Seed(RegHive.Machine, @"SOFTWARE\ApexRigTest", "a", new RegistryValue(RegKind.DWord, 1u));
        Detector().Detect(Safe("x.y").WithActions(Reg("a"), Reg("b")).Build()).State.ShouldBe(TweakState.Partial);
    }

    [Fact]
    public void Missing_target_ignored_when_other_actions_exist()
    {
        _reg.Seed(RegHive.Machine, @"SOFTWARE\ApexRigTest", "a", new RegistryValue(RegKind.DWord, 1u));
        var t = Safe("x.y").WithActions(Reg("a"), new ServiceStartAction("Gone", ServiceStart.Disabled, ServiceStart.Manual, false)).Build();
        Detector().Detect(t).State.ShouldBe(TweakState.Applied);
    }

    [Fact]
    public void All_targets_missing_is_NotApplicable_TargetMissing()
    {
        var t = Safe("x.y").WithActions(new ServiceStartAction("Gone", ServiceStart.Disabled, ServiceStart.Manual, false)).Build();
        var s = Detector().Detect(t);
        s.State.ShouldBe(TweakState.NotApplicable);
        s.Reason.ShouldBe(NotApplicableReason.TargetMissing);
    }

    [Fact]
    public void Active_warning_included_only_when_condition_true()
    {
        var t = Advanced("w.x").Warn(KnownConditions.ActiveIsWifi).Build();
        _cond.Set(KnownConditions.ActiveIsWifi, true);
        Detector().Detect(t).ActiveWarnings.Single().When.ShouldBe(KnownConditions.ActiveIsWifi);
        _cond.Set(KnownConditions.ActiveIsWifi, false);
        Detector().Detect(t).ActiveWarnings.ShouldBeEmpty();
    }

    [Fact]
    public void DetectAll_isolates_handler_exception_to_one_tweak()
    {
        var c = TweakBuilder.Catalog(Safe("bad.x").WithActions(Reg("boom")), Safe("ok.x"));
        var all = Detector(h: new ThrowingHandler("boom", new ActionDispatcher(_reg, _svc, new FakeTasks()))).DetectAll(c);
        all["bad.x"].State.ShouldBe(TweakState.NotApplicable);
        all["bad.x"].Reason.ShouldBe(NotApplicableReason.TargetMissing);
        all["ok.x"].State.ShouldBe(TweakState.NotApplied);
    }

    private sealed class ThrowingHandler(string name, IActionHandler inner) : IActionHandler
    {
        public ActionState Detect(TweakAction a) =>
            a is RegistrySetAction r && r.Name == name ? throw new UnauthorizedAccessException("denied") : inner.Detect(a);
        public ActionSnapshot Capture(TweakAction a) => inner.Capture(a);
        public void Apply(TweakAction a) => inner.Apply(a);
        public void Restore(ActionSnapshot s) => inner.Restore(s);
        public void ApplyDefault(TweakAction a) => inner.ApplyDefault(a);
        public bool? IsAtDefault(TweakAction a) => inner.IsAtDefault(a);
    }
}
