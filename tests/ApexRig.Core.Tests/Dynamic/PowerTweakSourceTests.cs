using ApexRig.Core.Catalog;
using ApexRig.Core.Dynamic;
using ApexRig.Core.Engine;
using ApexRig.Core.Tests.Fakes;

namespace ApexRig.Core.Tests.Dynamic;

public class PowerTweakSourceTests
{
    private static readonly IReadOnlyList<PowerSettingRef> Refs = PowerSettingsReference.LoadEmbedded();
    private static PowerSettingRef Ref(string key) => Refs.Single(r => r.Key == key);
    private static readonly Guid B = FakePower.Balanced;

    private readonly FakePower _power = new();
    private readonly PowerTweakSource _source;

    public PowerTweakSourceTests()
    {
        foreach (var r in Refs)
        {
            _power.Values[(B, r.Subgroup, r.Setting)] = (1, 1);
            _power.Values[(FakePower.HighPerformance, r.Subgroup, r.Setting)] = (1, 1);
        }
        _source = new PowerTweakSource(_power, Refs);
    }

    [Fact]
    public void Request_generates_tweak_with_action_targeting_scheme()
    {
        _source.Request(B, "cpu-min-state", 100, 5);

        var t = _source.Generate().ShouldHaveSingleItem();
        t.Id.ShouldBe(PowerTweakSource.IdFor(B, "cpu-min-state"));
        t.Id.ShouldBe("power.381b4222.cpu-min-state");
        t.Category.ShouldBe("Power plan settings");
        t.Title.ShouldStartWith("Balanced: Minimum processor state → ");
        t.Tier.ShouldBe(Tier.Advanced);
        t.Restart.ShouldBe(RestartKind.None);
        t.AppliesTo.MinBuild.ShouldBe(26100);
        var r = Ref("cpu-min-state");
        t.Actions.ShouldHaveSingleItem().ShouldBe(new PowerSettingAction(B, r.Subgroup, r.Setting, 100, 5, 1, 1));
    }

    [Fact]
    public void Request_again_replaces_previous_value()
    {
        _source.Request(B, "cpu-min-state", 100, 5);
        _source.Request(B, "cpu-min-state", 50, 50);

        var a = (PowerSettingAction)_source.Generate().ShouldHaveSingleItem().Actions[0];
        (a.Ac, a.Dc).ShouldBe((50u, 50u));
        (a.DefaultAc, a.DefaultDc).ShouldBe((1u, 1u), "the baseline is the plan value when re-requested");
    }

    [Fact]
    public void Request_back_to_current_value_after_an_earlier_request_keeps_a_tweak()
    {
        _source.Request(B, "cpu-min-state", 100, 5);
        _source.Request(B, "cpu-min-state", 1, 1);
        // Review I3: once requested, a request is kept (it may already be applied); it now targets the current value.
        var a = (PowerSettingAction)_source.Generate().ShouldHaveSingleItem().Actions[0];
        (a.Ac, a.Dc).ShouldBe((1u, 1u));
    }

    [Fact]
    public void Requests_for_different_plans_are_separate()
    {
        _source.Request(B, "cpu-min-state", 100, 5);
        _source.Request(FakePower.HighPerformance, "cpu-min-state", 100, 5);
        _source.Generate().Select(t => t.Id).ShouldBe(["power.381b4222.cpu-min-state", "power.8c5e7fda.cpu-min-state"], ignoreOrder: true);
    }

    [Fact]
    public void Forget_removes_request()
    {
        _source.Request(B, "cpu-min-state", 100, 5);
        _source.Forget(B, "cpu-min-state");
        _source.Generate().ShouldBeEmpty();
    }

    [Fact]
    public void Deleted_scheme_drops_its_tweaks()
    {
        _source.Request(FakePower.HighPerformance, "cpu-min-state", 100, 5);
        _power.Delete(FakePower.HighPerformance);
        _source.Generate().ShouldBeEmpty();
    }

    [Fact]
    public void Revert_of_vanished_power_tweak_is_skipped_not_blocking()
    {
        _source.Request(FakePower.HighPerformance, "cpu-min-state", 100, 5);
        var id = _source.Generate().Single().Id;
        _power.Delete(FakePower.HighPerformance);

        var set = new ChangeSet();
        set.Set(id, ChangeKind.Revert);
        var plan = new BatchPlanner(new TweakCatalog(_source.Generate()), new Dictionary<string, TweakStatus>()).Plan(set);

        plan.Blocking.ShouldBeEmpty();
        plan.Skipped.ShouldHaveSingleItem().TweakId.ShouldBe(id);
    }

    [Fact]
    public void Laptop_warning_when_dc_changes()
    {
        _source.Request(B, "cpu-min-state", 100, 5);
        _source.Request(B, "cpu-max-state", 100, 1);

        var tweaks = _source.Generate();
        var w = tweaks.Single(t => t.Id.EndsWith("cpu-min-state")).Warnings.ShouldHaveSingleItem();
        w.When.ShouldBe(KnownConditions.IsLaptop);
        w.Message.ShouldBe("You're on a laptop: this changes battery behaviour.");
        tweaks.Single(t => t.Id.EndsWith("cpu-max-state")).Warnings.ShouldBeEmpty();
    }

    [Fact]
    public void Invalid_percent_or_choice_rejected()
    {
        Should.Throw<ArgumentOutOfRangeException>(() => _source.Request(B, "cpu-min-state", 101, 5));
        Should.Throw<ArgumentOutOfRangeException>(() => _source.Request(B, "cpu-boost-mode", 5, 1));
        Should.Throw<ArgumentException>(() => _source.Request(B, "no-such-key", 1, 1));
        _source.Generate().ShouldBeEmpty();
    }

    [Fact]
    public void Missing_setting_on_plan_rejected()
    {
        _power.Values.Remove((B, Ref("pcie-aspm").Subgroup, Ref("pcie-aspm").Setting));
        Should.Throw<InvalidOperationException>(() => _source.Request(B, "pcie-aspm", 0, 0));
    }

    [Fact]
    public void RequestRecommended_creates_entries_only_for_refs_with_recommendations()
    {
        _source.RequestRecommended(B);

        var keys = _source.Generate().Select(t => t.Id["power.381b4222.".Length..]).ToList();
        keys.ShouldBe(Refs.Where(r => r.ApexRecommendedAc is not null).Select(r => r.Key), ignoreOrder: true);
        keys.ShouldNotContain("sleep-after");
    }

    [Fact]
    public void RequestRecommended_skips_settings_the_plan_lacks()
    {
        _power.Values.Remove((B, Ref("pcie-aspm").Subgroup, Ref("pcie-aspm").Setting));
        _source.RequestRecommended(B);
        _source.Generate().ShouldNotContain(t => t.Id.EndsWith("pcie-aspm"));
    }

    [Fact]
    public void Generated_tweaks_pass_CatalogValidator()
    {
        _source.RequestRecommended(B);
        _source.RequestRecommended(FakePower.HighPerformance);
        CatalogValidator.Validate(new TweakCatalog(_source.Generate()), KnownConditions.All)
            .Select(e => $"{e.TweakId} [{e.Rule}] {e.Message}").ShouldBeEmpty();
    }

    [Fact]
    public void Value_text_formats_by_kind()
    {
        _source.Request(B, "usb-selective-suspend", 0, 1);
        _source.Request(B, "disk-idle", 0, 600);
        var t = _source.Generate();
        t.Single(x => x.Id.EndsWith("usb-selective-suspend")).Title.ShouldEndWith("→ plugged in Disabled, battery Enabled");
        t.Single(x => x.Id.EndsWith("disk-idle")).Title.ShouldEndWith("→ plugged in Never, battery 10 min");
    }
}
