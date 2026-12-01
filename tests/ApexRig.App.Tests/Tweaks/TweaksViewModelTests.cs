using ApexRig.App.Tweaks;
using ApexRig.Core.Catalog;
using ApexRig.Core.Engine;
using ApexRig.Core.Tests.Fakes;
using static ApexRig.Core.Tests.Fakes.TweakBuilder;

namespace ApexRig.App.Tests.Tweaks;

public sealed class TweaksViewModelTests : IDisposable
{
    private TestWorld _w = new();
    public void Dispose() => _w.Dispose();

    private TweaksViewModel Vm(params TweakBuilder[] tweaks)
    {
        _w.Dispose();
        _w = new TestWorld(tweaks);
        return new TweaksViewModel(_w.State, _w.Set, _w.Settings);
    }

    private static TweakCardViewModel Card(TweaksViewModel vm, string id) => vm.AllCards.Single(c => c.Definition.Id == id);

    [Fact]
    public void Toggle_on_stages_apply_and_back_unstages()
    {
        var vm = Vm(Safe("a.a"));
        var c = Card(vm, "a.a");
        c.IsOn.ShouldBeFalse();
        c.IsOn = true;
        _w.Set.Items["a.a"].ShouldBe(ChangeKind.Apply);
        c.IsPending.ShouldBeTrue();
        c.IsOn = false;
        _w.Set.Items.ShouldBeEmpty();
        c.IsPending.ShouldBeFalse();
    }

    [Fact]
    public void Toggle_off_applied_stages_revert()
    {
        var w = Vm(Safe("a.a"));
        _w.MarkApplied("a.a");
        _w.State.Refresh();
        var c = Card(w, "a.a");
        c.IsOn.ShouldBeTrue();
        c.IsOn = false;
        _w.Set.Items["a.a"].ShouldBe(ChangeKind.Revert);
    }

    [Fact]
    public void Partial_toggle_on_stages_apply()
    {
        var vm = Vm(Safe("p.p").WithActions(Reg("p1"), Reg("p2")));
        _w.MarkApplied("p1");
        _w.State.Refresh();
        var c = Card(vm, "p.p");
        c.IsPartial.ShouldBeTrue();
        c.IsOn.ShouldBeFalse();
        c.IsOn = true;
        _w.Set.Items["p.p"].ShouldBe(ChangeKind.Apply);
    }

    [Fact]
    public void Card_reflects_changes_made_to_changeset_elsewhere()
    {
        var vm = Vm(Safe("a.a"));
        var c = Card(vm, "a.a");
        var raised = new List<string?>();
        c.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        _w.Set.Set("a.a", ChangeKind.Apply);
        c.IsOn.ShouldBeTrue();
        raised.ShouldContain(nameof(TweakCardViewModel.IsOn));
    }

    [Fact]
    public void Advanced_hidden_when_mode_off()
    {
        var vm = Vm(Safe("s.s"), Advanced("a.a"), Critical("c.c"));
        vm.VisibleCards.Select(c => c.Definition.Id).ShouldBe(["s.s"]);
        _w.Settings.Update(s => s with { AdvancedMode = true });
        vm.VisibleCards.Select(c => c.Definition.Id).ShouldBe(["s.s", "a.a", "c.c"]);
    }

    [Fact]
    public void Search_matches_tags_and_id()
    {
        var vm = Vm(Safe("net.wifi").With(t => t with { Tags = ["wireless"] }), Safe("ui.anim"));
        vm.Search = "WIRELESS";
        vm.VisibleCards.Select(c => c.Definition.Id).ShouldBe(["net.wifi"]);
        vm.Search = "ui.an";
        vm.VisibleCards.Select(c => c.Definition.Id).ShouldBe(["ui.anim"]);
        vm.Search = "Title net";
        vm.VisibleCards.Select(c => c.Definition.Id).ShouldBe(["net.wifi"]);
        vm.Search = "";
        vm.VisibleCards.Count.ShouldBe(2);
    }

    [Fact]
    public void Category_filter_limits_cards()
    {
        var vm = Vm(Safe("a.a").With(t => t with { Category = "Privacy" }), Safe("b.b").With(t => t with { Category = "Explorer" }));
        vm.Categories.ShouldBe([TweaksViewModel.AllCategories, "Privacy", "Explorer"]);
        vm.SelectedCategory = "Explorer";
        vm.VisibleCards.Select(c => c.Definition.Id).ShouldBe(["b.b"]);
    }

    [Fact]
    public void NotApplicable_card_disabled_with_reason_text()
    {
        var vm = Vm(Safe("old.old").Applies(new AppliesTo(99999, null, null, [])),
                    Safe("wifi.wifi").Applies(new AppliesTo(26100, null, null, [KnownConditions.HasWifiAdapter])),
                    Safe("gone.gone").WithActions(new ServiceStartAction("Gone", ServiceStart.Disabled, ServiceStart.Manual, false)));
        vm.VisibleCards.ShouldBeEmpty();
        vm.ShowNotApplicable = true;
        Card(vm, "old.old").IsEnabled.ShouldBeFalse();
        Card(vm, "old.old").NotApplicableText.ShouldBe("Requires Windows 11 build 99999 or later");
        Card(vm, "wifi.wifi").NotApplicableText.ShouldBe("Wi-Fi adapter not found");
        Card(vm, "gone.gone").NotApplicableText.ShouldBe("Not found on this PC");
    }

    [Fact]
    public void Pending_only_filter_shows_staged_cards()
    {
        var vm = Vm(Safe("a.a"), Safe("b.b"));
        Card(vm, "b.b").IsOn = true;
        vm.PendingOnly = true;
        vm.VisibleCards.Select(c => c.Definition.Id).ShouldBe(["b.b"]);
    }

    [Fact]
    public void Refresh_updates_card_state()
    {
        var vm = Vm(Safe("a.a"));
        _w.MarkApplied("a.a");
        _w.State.Refresh();
        Card(vm, "a.a").IsOn.ShouldBeTrue();
    }
}

public sealed class PendingBarViewModelTests : IDisposable
{
    private TestWorld _w = new();
    public void Dispose() => _w.Dispose();

    private PendingBarViewModel Bar(params TweakBuilder[] tweaks)
    {
        _w.Dispose();
        _w = new TestWorld(tweaks);
        return new PendingBarViewModel(_w.State, _w.Set, _w.Settings, () => Task.CompletedTask);
    }

    [Fact]
    public void Pending_bar_hidden_when_empty()
    {
        var bar = Bar(Safe("a.a"));
        bar.IsVisible.ShouldBeFalse();
        bar.Count.ShouldBe(0);
    }

    [Fact]
    public void Pending_bar_shows_highest_tier_and_reboot()
    {
        var bar = Bar(Safe("a.a"), Advanced("b.b").Restart(RestartKind.Reboot));
        _w.Set.Set("a.a", ChangeKind.Apply);
        _w.Set.Set("b.b", ChangeKind.Apply);
        bar.IsVisible.ShouldBeTrue();
        bar.Count.ShouldBe(2);
        bar.HighestTier.ShouldBe(Tier.Advanced);
        bar.Restart.ShouldBe(RestartKind.Reboot);
        bar.CanApply.ShouldBeTrue();
    }

    [Fact]
    public void Hidden_advanced_changes_are_counted_when_mode_off()
    {
        var bar = Bar(Safe("a.a"), Advanced("b.b"));
        _w.Set.Set("b.b", ChangeKind.Apply);
        bar.HiddenAdvancedCount.ShouldBe(1);
        bar.HiddenText.ShouldBe("+1 hidden advanced change");
        _w.Settings.Update(s => s with { AdvancedMode = true });
        bar.HiddenAdvancedCount.ShouldBe(0);
    }

    [Fact]
    public void Blocking_problem_disables_apply()
    {
        var bar = Bar(Safe("a.a"), Safe("b.b").ConflictsWith("a.a"));
        _w.MarkApplied("a.a");
        _w.State.Refresh();
        _w.Set.Set("b.b", ChangeKind.Apply);
        bar.CanApply.ShouldBeFalse();
        bar.BlockingText.ShouldContain("conflicts with");
    }

    [Fact]
    public void Discard_clears_changeset()
    {
        var bar = Bar(Safe("a.a"));
        _w.Set.Set("a.a", ChangeKind.Apply);
        bar.DiscardCommand.Execute(null);
        _w.Set.Items.ShouldBeEmpty();
        bar.IsVisible.ShouldBeFalse();
    }
}
