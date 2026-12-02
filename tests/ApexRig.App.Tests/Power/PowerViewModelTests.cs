using ApexRig.App.Power;
using ApexRig.App.Tests.Presets;
using ApexRig.Core.Catalog;
using ApexRig.Core.Dynamic;
using ApexRig.Core.Engine;
using ApexRig.Core.Tests.Fakes;

namespace ApexRig.App.Tests.Power;

public sealed class PowerViewModelTests : IDisposable
{
    private static readonly IReadOnlyList<PowerSettingRef> Refs = PowerSettingsReference.LoadEmbedded();
    private static readonly Guid B = FakePower.Balanced, Hp = FakePower.HighPerformance;

    private readonly FakePower _power = new();
    private readonly PowerTweakSource _source;
    private readonly TestWorld _w;
    private readonly FakeFiles _dialogs = new();

    public PowerViewModelTests()
    {
        foreach (var r in Refs)
            foreach (var plan in new[] { B, Hp })
                _power.Values[(plan, r.Subgroup, r.Setting)] = (1, 1);
        _source = new PowerTweakSource(_power, Refs);
        _w = new TestWorld(_power, [_source]);
    }

    private PowerViewModel Vm() => new(_w.State, _power, _source, _w.Set, _dialogs, _w.Conditions);

    private Guid AddCustomPlan(string name = "Mine")
    {
        var id = _power.Duplicate(B, name);
        return id;
    }

    [Fact]
    public void Plans_listed_with_active_selected_by_default()
    {
        _power.Active = Hp;
        var vm = Vm();
        vm.Plans.Select(p => p.Name).ShouldBe(["Balanced", "High performance"], ignoreOrder: true);
        vm.SelectedPlan!.Id.ShouldBe(Hp);
        vm.SelectedPlan.IsActive.ShouldBeTrue();
        vm.Plans.ShouldAllBe(p => p.IsBuiltIn && !p.CanDelete);
        vm.Settings.Count.ShouldBe(Refs.Count);
    }

    [Fact]
    public void Settings_omit_those_the_plan_lacks()
    {
        var aspm = Refs.Single(r => r.Key == "pcie-aspm");
        _power.Values.Remove((B, aspm.Subgroup, aspm.Setting));
        Vm().Settings.ShouldNotContain(s => s.Key == "pcie-aspm");
    }

    [Fact]
    public async Task Delete_active_or_builtin_refused_with_warning()
    {
        var custom = AddCustomPlan();
        _power.Active = custom;
        var vm = Vm();

        await vm.DeleteCommand.ExecuteAsync(vm.Plans.Single(p => p.Id == custom));
        vm.Warning.ShouldNotBeNull();
        vm.Warning.ShouldContain("active");

        await vm.DeleteCommand.ExecuteAsync(vm.Plans.Single(p => p.Id == Hp));
        vm.Warning.ShouldContain("built into Windows");

        _dialogs.Confirms.ShouldBe(0);
        _power.Names.Keys.ShouldContain(custom);
        _power.Names.Keys.ShouldContain(Hp);
    }

    [Fact]
    public async Task Delete_requires_confirmation()
    {
        var custom = AddCustomPlan();
        var vm = Vm();
        var card = vm.Plans.Single(p => p.Id == custom);
        card.CanDelete.ShouldBeTrue();

        _dialogs.ConfirmResult = false;
        await vm.DeleteCommand.ExecuteAsync(card);
        _power.Names.Keys.ShouldContain(custom);

        _dialogs.ConfirmResult = true;
        await vm.DeleteCommand.ExecuteAsync(card);
        _power.Names.Keys.ShouldNotContain(custom);
        vm.Plans.ShouldNotContain(p => p.Id == custom);
        _dialogs.Confirms.ShouldBe(2);
    }

    [Fact]
    public async Task Rename_rejects_empty_and_overlong()
    {
        var custom = AddCustomPlan("Old");
        var vm = Vm();
        var card = vm.Plans.Single(p => p.Id == custom);

        _dialogs.PromptResult = "   ";
        await vm.RenameCommand.ExecuteAsync(card);
        vm.Warning.ShouldNotBeNull();
        _power.Names[custom].ShouldBe("Old");

        _dialogs.PromptResult = new string('x', 101);
        await vm.RenameCommand.ExecuteAsync(card);
        vm.Warning.ShouldContain("100");
        _power.Names[custom].ShouldBe("Old");

        _dialogs.PromptResult = "  New name  ";
        await vm.RenameCommand.ExecuteAsync(card);
        vm.Warning.ShouldBeNull();
        _power.Names[custom].ShouldBe("New name");
        vm.Plans.Single(p => p.Id == custom).Name.ShouldBe("New name");
    }

    [Fact]
    public async Task Rename_cancelled_does_nothing()
    {
        var custom = AddCustomPlan("Old");
        var vm = Vm();
        _dialogs.PromptResult = null;
        await vm.RenameCommand.ExecuteAsync(vm.Plans.Single(p => p.Id == custom));
        vm.Warning.ShouldBeNull();
        _power.Names[custom].ShouldBe("Old");
    }

    [Fact]
    public async Task CreateApexPlan_duplicates_ultimate_or_falls_back_to_high_performance()
    {
        var vm = Vm();
        await vm.CreateApexPlanCommand.ExecuteAsync(null);
        _power.Calls.ShouldContain($"duplicate {FakePower.Ultimate}");
        vm.SelectedPlan!.Name.ShouldBe("ApexRig High Performance");

        _power.UltimateAvailable = false;
        _power.Calls.Clear();
        await vm.CreateApexPlanCommand.ExecuteAsync(null);
        _power.Calls.ShouldContain($"duplicate {Hp}");
        vm.SelectedPlan!.Name.ShouldBe("ApexRig High Performance");
        vm.Plans.Count(p => p.Name == "ApexRig High Performance").ShouldBe(2);
        vm.Warning.ShouldBeNull();
    }

    [Fact]
    public async Task Duplicate_and_activate_update_plans()
    {
        var vm = Vm();
        await vm.DuplicateCommand.ExecuteAsync(vm.Plans.Single(p => p.Id == Hp));
        vm.Plans.ShouldContain(p => p.Name == "High performance (copy)");

        await vm.ActivateCommand.ExecuteAsync(vm.Plans.Single(p => p.Id == Hp));
        _power.Active.ShouldBe(Hp);
        vm.Plans.Single(p => p.IsActive).Id.ShouldBe(Hp);
    }

    [Fact]
    public void StageEdit_adds_power_tweak_to_pending()
    {
        var vm = Vm();
        var row = vm.Settings.Single(s => s.Key == "cpu-min-state");
        row.TargetAc = 100;
        row.TargetDc = 5;

        vm.StageEditCommand.Execute(row);

        var id = PowerTweakSource.IdFor(B, "cpu-min-state");
        _w.Set.Items.ShouldContainKey(id);
        _w.Set.Items[id].ShouldBe(ChangeKind.Apply);
        _w.State.Catalog.Find(id).ShouldNotBeNull();
        vm.Settings.Single(s => s.Key == "cpu-min-state").IsPending.ShouldBeTrue();
    }

    [Fact]
    public void StageEdit_back_to_current_value_unstages()
    {
        var vm = Vm();
        var row = vm.Settings.Single(s => s.Key == "cpu-min-state");
        row.TargetAc = 100;
        vm.StageEditCommand.Execute(row);
        row = vm.Settings.Single(s => s.Key == "cpu-min-state");
        row.TargetAc = 1;
        vm.StageEditCommand.Execute(row);
        _w.Set.Items.ShouldBeEmpty();
        vm.Warning.ShouldNotBeNull();   // review I3: say why nothing was staged
    }

    [Fact]
    public void StageEdit_invalid_value_shows_warning()
    {
        var vm = Vm();
        var row = vm.Settings.Single(s => s.Key == "cpu-min-state");
        row.TargetAc = 150;
        vm.StageEditCommand.Execute(row);
        vm.Warning.ShouldNotBeNull();
        _w.Set.Items.ShouldBeEmpty();
    }

    [Fact]
    public void StageRecommended_stages_all_recommended()
    {
        var vm = Vm();
        vm.StageRecommendedCommand.Execute(null);

        var expected = Refs.Where(r => r.ApexRecommendedAc is not null).Select(r => PowerTweakSource.IdFor(B, r.Key));
        _w.Set.Items.Keys.ShouldBe(expected, ignoreOrder: true);
        _w.Set.Items.Values.ShouldAllBe(k => k == ChangeKind.Apply);
    }

    [Fact]
    public async Task Vanished_plan_requests_are_removed_from_pending()
    {
        var custom = AddCustomPlan();
        var vm = Vm();
        vm.SelectedPlan = vm.Plans.Single(p => p.Id == custom);
        var row = vm.Settings.Single(s => s.Key == "usb-selective-suspend");
        row.TargetAc = 0;
        vm.StageEditCommand.Execute(row);
        _w.Set.Items.Count.ShouldBe(1);
        _w.Set.Set("other.tweak", ChangeKind.Apply);

        await vm.DeleteCommand.ExecuteAsync(vm.Plans.Single(p => p.Id == custom));

        _w.Set.Items.Keys.ShouldBe(["other.tweak"]);
        vm.SelectedPlan!.Id.ShouldBe(B);
    }

    [Fact]
    public async Task Show_in_windows_unhides_after_confirmation()
    {
        var boost = Refs.Single(r => r.Key == "cpu-boost-mode");
        _power.Hidden.Add((boost.Subgroup, boost.Setting));
        var vm = Vm();
        var row = vm.Settings.Single(s => s.Key == "cpu-boost-mode");
        row.IsHiddenInWindows.ShouldBeTrue();

        _dialogs.ConfirmResult = false;
        await vm.ShowInWindowsCommand.ExecuteAsync(row);
        _power.Hidden.ShouldContain((boost.Subgroup, boost.Setting));

        _dialogs.ConfirmResult = true;
        await vm.ShowInWindowsCommand.ExecuteAsync(row);
        _power.Hidden.ShouldNotContain((boost.Subgroup, boost.Setting));
        vm.Settings.Single(s => s.Key == "cpu-boost-mode").IsHiddenInWindows.ShouldBeFalse();
    }

    [Fact]
    public void Laptop_shows_banner()
    {
        Vm().IsLaptop.ShouldBeFalse();
        _w.Conditions.Set(KnownConditions.IsLaptop, true);
        Vm().IsLaptop.ShouldBeTrue();
    }

    [Fact]
    public void Seconds_rows_edit_in_minutes()
    {
        var row = Vm().Settings.Single(s => s.Key == "disk-idle");
        row.TargetAcMinutes = 10;
        row.TargetAc.ShouldBe(600u);
        row.CurrentText.ShouldContain("1 s");
    }

    public void Dispose() => _w.Dispose();
}
