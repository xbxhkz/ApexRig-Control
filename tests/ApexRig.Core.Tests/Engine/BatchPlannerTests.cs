using ApexRig.Core.Catalog;
using ApexRig.Core.Engine;
using ApexRig.Core.Tests.Fakes;
using static ApexRig.Core.Tests.Fakes.TweakBuilder;

namespace ApexRig.Core.Tests.Engine;

public class BatchPlannerTests
{
    private static Dictionary<string, TweakStatus> Status(TweakCatalog c, params (string id, TweakState s)[] overrides)
    {
        var d = c.Tweaks.ToDictionary(t => t.Id, t => new TweakStatus(t.Id, TweakState.NotApplied, NotApplicableReason.None, t.Warnings));
        foreach (var (id, s) in overrides)
            d[id] = d[id] with { State = s, Reason = s == TweakState.NotApplicable ? NotApplicableReason.TargetMissing : NotApplicableReason.None };
        return d;
    }

    private static ChangeSet Set(params (string id, ChangeKind k)[] items)
    {
        var s = new ChangeSet();
        foreach (var (id, k) in items) s.Set(id, k);
        return s;
    }

    [Fact]
    public void ChangeSet_raises_changed_and_replaces_entries()
    {
        var s = new ChangeSet();
        var raised = 0;
        s.Changed += (_, _) => raised++;
        s.Set("a.b", ChangeKind.Apply);
        s.Set("a.b", ChangeKind.Revert);
        s.Items["a.b"].ShouldBe(ChangeKind.Revert);
        s.Remove("a.b");
        s.Items.ShouldBeEmpty();
        s.Set("c.d", ChangeKind.Apply);
        s.Clear();
        raised.ShouldBe(5);
    }

    [Fact]
    public void Adds_missing_dependency_first()
    {
        var c = TweakBuilder.Catalog(Safe("a.a"), Safe("b.b").DependsOn("a.a"), Safe("c.c").DependsOn("b.b"));
        var plan = new BatchPlanner(c, Status(c)).Plan(Set(("c.c", ChangeKind.Apply)));
        plan.Changes.Select(x => x.Tweak.Id).ShouldBe(["a.a", "b.b", "c.c"]);
        plan.Changes.Select(x => x.AddedAsDependency).ShouldBe([true, true, false]);
        plan.Blocking.ShouldBeEmpty();
    }

    [Fact]
    public void Dependency_already_applied_not_added()
    {
        var c = TweakBuilder.Catalog(Safe("a.a"), Safe("b.b").DependsOn("a.a"));
        var plan = new BatchPlanner(c, Status(c, ("a.a", TweakState.Applied))).Plan(Set(("b.b", ChangeKind.Apply)));
        plan.Changes.Select(x => x.Tweak.Id).ShouldBe(["b.b"]);
    }

    [Fact]
    public void Dependency_already_staged_not_duplicated()
    {
        var c = TweakBuilder.Catalog(Safe("a.a"), Safe("b.b").DependsOn("a.a"));
        var plan = new BatchPlanner(c, Status(c)).Plan(Set(("b.b", ChangeKind.Apply), ("a.a", ChangeKind.Apply)));
        plan.Changes.Select(x => (x.Tweak.Id, x.AddedAsDependency)).ShouldBe([("a.a", false), ("b.b", false)]);
    }

    [Fact]
    public void Conflict_with_applied_is_blocking()
    {
        var c = TweakBuilder.Catalog(Safe("a.a"), Safe("b.b").ConflictsWith("a.a"));
        var plan = new BatchPlanner(c, Status(c, ("a.a", TweakState.Applied))).Plan(Set(("b.b", ChangeKind.Apply)));
        plan.Blocking.Single().Message.ShouldContain("Title a.a");
    }

    [Fact]
    public void Conflict_declared_on_other_side_is_blocking()
    {
        var c = TweakBuilder.Catalog(Safe("a.a").ConflictsWith("b.b"), Safe("b.b"));
        var plan = new BatchPlanner(c, Status(c)).Plan(Set(("a.a", ChangeKind.Apply), ("b.b", ChangeKind.Apply)));
        plan.Blocking.ShouldNotBeEmpty();
    }

    [Fact]
    public void Conflict_with_applied_tweak_being_reverted_is_not_blocking()
    {
        var c = TweakBuilder.Catalog(Safe("a.a"), Safe("b.b").ConflictsWith("a.a"));
        var plan = new BatchPlanner(c, Status(c, ("a.a", TweakState.Applied)))
            .Plan(Set(("a.a", ChangeKind.Revert), ("b.b", ChangeKind.Apply)));
        plan.Blocking.ShouldBeEmpty();
    }

    [Fact]
    public void Revert_of_depended_on_tweak_is_blocking()
    {
        var c = TweakBuilder.Catalog(Safe("a.a"), Safe("b.b").DependsOn("a.a"));
        var plan = new BatchPlanner(c, Status(c, ("a.a", TweakState.Applied), ("b.b", TweakState.Applied)))
            .Plan(Set(("a.a", ChangeKind.Revert)));
        plan.Blocking.Single().Message.ShouldContain("Title b.b depends on this");
    }

    [Fact]
    public void Revert_of_both_dependent_and_dependency_orders_dependent_first()
    {
        var c = TweakBuilder.Catalog(Safe("a.a"), Safe("b.b").DependsOn("a.a"));
        var plan = new BatchPlanner(c, Status(c, ("a.a", TweakState.Applied), ("b.b", TweakState.Applied)))
            .Plan(Set(("a.a", ChangeKind.Revert), ("b.b", ChangeKind.Revert)));
        plan.Blocking.ShouldBeEmpty();
        plan.Changes.Select(x => x.Tweak.Id).ShouldBe(["b.b", "a.a"]);
    }

    [Fact]
    public void HighestTier_and_Restart_are_maxima()
    {
        var c = TweakBuilder.Catalog(Safe("a.a").Restart(RestartKind.Explorer), Critical("b.b").Restart(RestartKind.Reboot), Advanced("c.c"));
        var plan = new BatchPlanner(c, Status(c)).Plan(Set(("a.a", ChangeKind.Apply), ("b.b", ChangeKind.Apply), ("c.c", ChangeKind.Apply)));
        plan.HighestTier.ShouldBe(Tier.Critical);
        plan.Restart.ShouldBe(RestartKind.Reboot);
    }

    [Fact]
    public void Breaks_and_warnings_aggregated_with_titles()
    {
        var c = TweakBuilder.Catalog(Safe("a.a").Breaks("Wi-Fi").Warn("network.activeIsWifi"), Safe("b.b").Breaks("Printing"));
        var plan = new BatchPlanner(c, Status(c)).Plan(Set(("a.a", ChangeKind.Apply), ("b.b", ChangeKind.Apply)));
        plan.Breaks.Select(b => (b.TweakTitle, b.Item.Feature)).ShouldBe([("Title a.a", "Wi-Fi"), ("Title b.b", "Printing")]);
        plan.ActiveWarnings.Single().TweakTitle.ShouldBe("Title a.a");
    }

    [Fact]
    public void Reverts_do_not_contribute_breaks_or_warnings()
    {
        var c = TweakBuilder.Catalog(Safe("a.a").Breaks("Wi-Fi").Warn("network.activeIsWifi"));
        var plan = new BatchPlanner(c, Status(c, ("a.a", TweakState.Applied))).Plan(Set(("a.a", ChangeKind.Revert)));
        plan.Breaks.ShouldBeEmpty();
        plan.ActiveWarnings.ShouldBeEmpty();
    }

    [Fact]
    public void NotApplicable_in_set_is_blocking()
    {
        var c = TweakBuilder.Catalog(Safe("a.a"));
        new BatchPlanner(c, Status(c, ("a.a", TweakState.NotApplicable))).Plan(Set(("a.a", ChangeKind.Apply)))
            .Blocking.ShouldNotBeEmpty();
    }

    [Fact]
    public void Dependency_cycle_is_blocking_not_stack_overflow()
    {
        var c = TweakBuilder.Catalog(Safe("a.a").DependsOn("b.b"), Safe("b.b").DependsOn("a.a"));
        new BatchPlanner(c, Status(c)).Plan(Set(("a.a", ChangeKind.Apply)))
            .Blocking.ShouldContain(p => p.Message.Contains("cycle"));
    }

    [Fact]
    public void Unknown_id_in_set_is_blocking()
    {
        var c = TweakBuilder.Catalog(Safe("a.a"));
        new BatchPlanner(c, Status(c)).Plan(Set(("zz.zz", ChangeKind.Apply))).Blocking.ShouldNotBeEmpty();
    }
}
