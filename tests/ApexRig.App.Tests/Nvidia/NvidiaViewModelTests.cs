using ApexRig.App.Nvidia;
using ApexRig.App.Tests.Presets;
using ApexRig.Core.Catalog;
using ApexRig.Core.Dynamic;
using ApexRig.Core.Engine;
using ApexRig.Core.Nvidia;
using ApexRig.Core.Platform;
using ApexRig.Core.Tests.Fakes;

namespace ApexRig.App.Tests.Nvidia;

public sealed class NvidiaViewModelTests : IDisposable
{
    private const string G = FakeNvidia.Global;
    private const uint Pstate = 0x1057EB71;     // curated, labels
    private const uint Frl = 0x10835002;        // curated
    private const uint Hidden = 0x10835000;     // Profile Inspector only
    private const uint Mystery = 0x7EADBEEF;    // unknown

    private readonly FakeNvidia _nv = new();
    private readonly NvidiaTweakSource _source;
    private readonly TestWorld _w;
    private readonly FakeFiles _files = new();

    public NvidiaViewModelTests()
    {
        _nv.Available.Add(new NvidiaAvailableSetting(Pstate, "Power management mode", []));
        _nv.Available.Add(new NvidiaAvailableSetting(Frl, "Frame Rate Limiter", []));
        _nv.Values[G][Hidden] = 1;        // a hidden setting set on the global profile (like the NVIDIA App's DLSS overrides)
        _nv.Defaults[Hidden] = 0;
        _source = new NvidiaTweakSource(_nv, NvidiaCurated.LoadEmbedded(), NvidiaSettingNames.LoadEmbedded());
        _w = new TestWorld(_nv, [_source]);
    }

    private NvidiaViewModel Vm() => new(_w.State, _nv, _source, _w.Set, _w.Settings, NvidiaCurated.LoadEmbedded(),
        NvidiaSettingNames.LoadEmbedded(), _files);

    private void Advanced() => _w.Settings.Update(s => s with { AdvancedMode = true });
    private static NvidiaSettingRow Row(NvidiaViewModel vm, uint id) => vm.ExploreRows.Single(r => r.Id == id);

    [Fact]
    public void Opens_on_global_profile_explore()
    {
        var vm = Vm();
        vm.SelectedProfile.ShouldBe(G);
        vm.ExploreRows.ShouldNotBeEmpty();
    }

    [Fact]
    public void Explore_includes_available_and_hidden_set_settings()
    {
        var vm = Vm();
        vm.ExploreRows.Select(r => r.Id).ShouldBe([Pstate, Frl, Hidden], ignoreOrder: true);
        var hidden = Row(vm, Hidden);
        hidden.Name.ShouldBe("Ultra Low Latency - Enabled");
        hidden.IsChanged.ShouldBeTrue();
        hidden.SetByApexRig.ShouldBeFalse();
        hidden.CurrentText.ShouldBe("On");
        Row(vm, Pstate).CurrentText.ShouldBe("Not set (driver default)");
        Row(vm, Pstate).IsChanged.ShouldBeFalse();
    }

    [Fact]
    public void Search_matches_name_and_hex_id()
    {
        var vm = Vm();
        vm.Search = "power";
        vm.ExploreRows.ShouldHaveSingleItem().Id.ShouldBe(Pstate);
        vm.Search = "10835002";
        vm.ExploreRows.ShouldHaveSingleItem().Id.ShouldBe(Frl);
        vm.Search = "";
        vm.ExploreRows.Count.ShouldBe(3);
    }

    [Fact]
    public void Changed_only_filter()
    {
        var vm = Vm();
        vm.ChangedOnly = true;
        vm.ExploreRows.ShouldHaveSingleItem().Id.ShouldBe(Hidden);
    }

    [Fact]
    public void Read_only_without_advanced()
    {
        var vm = Vm();
        vm.CanEdit.ShouldBeFalse();
        var row = Row(vm, Pstate);
        row.IsEditable.ShouldBeFalse();
        row.TargetValue = 1;
        vm.StageValueCommand.Execute(row);
        _w.Set.Items.ShouldBeEmpty();
    }

    [Fact]
    public void Stage_value_adds_pending_tweak()
    {
        Advanced();
        var vm = Vm();
        var row = Row(vm, Pstate);
        row.IsEditable.ShouldBeTrue();
        row.TargetValue = 1;
        vm.StageValueCommand.Execute(row);

        var id = NvidiaTweakSource.IdFor(G, Pstate);
        _w.Set.Items[id].ShouldBe(ChangeKind.Apply);
        _w.State.Catalog.Find(id)!.Title.ShouldBe("Base Profile: Power management mode → Prefer maximum performance");
        Row(vm, Pstate).IsPending.ShouldBeTrue();
        _nv.Calls.ShouldBeEmpty();   // nothing written until Apply
    }

    [Fact]
    public void Stage_reset_adds_unset_tweak()
    {
        Advanced();
        var vm = Vm();
        vm.StageResetCommand.Execute(Row(vm, Hidden));
        _w.State.Catalog.Find(NvidiaTweakSource.IdFor(G, Hidden))!.Actions.Single().ShouldBe(new NvidiaUnsetAction(G, Hidden));
        _w.Set.Items.ShouldContainKey(NvidiaTweakSource.IdFor(G, Hidden));
    }

    [Fact]
    public void Staging_current_state_warns_and_adds_nothing()
    {
        Advanced();
        var vm = Vm();
        var row = Row(vm, Hidden);
        row.TargetValue = 1;
        vm.StageValueCommand.Execute(row);
        _w.Set.Items.ShouldBeEmpty();
        vm.Warning.ShouldNotBeNull();
    }

    [Fact]
    public void Non_dword_rows_not_editable()
    {
        Advanced();
        _nv.Values[G][0x12345678] = 0;
        _nv.StringSettings.Add(0x12345678);
        var vm = Vm();
        var row = Row(vm, 0x12345678);
        row.IsEditable.ShouldBeFalse();
        row.CurrentText.ShouldBe("(text value)");
    }

    [Fact]
    public void Typed_value_accepts_hex_and_decimal_and_rejects_junk()
    {
        Advanced();
        var vm = Vm();
        var row = Row(vm, Frl);
        row.TargetText = "0x3C";
        row.TargetValue.ShouldBe(60u);
        row.TargetText = "144";
        row.TargetValue.ShouldBe(144u);
        row.TargetText = "lots";
        row.TargetValue.ShouldBeNull();
        vm.StageValueCommand.Execute(row);
        vm.Warning.ShouldNotBeNull();
        _w.Set.Items.ShouldBeEmpty();
    }

    [Fact]
    public void Curated_rows_use_labels_and_recommended()
    {
        var vm = Vm();
        vm.CuratedRows.Count.ShouldBe(NvidiaCurated.LoadEmbedded().Count);
        var pstate = vm.CuratedRows.Single(r => r.Id == Pstate);
        pstate.Options.ShouldContain(o => o.Value == 1 && o.Label == "Prefer maximum performance");
        pstate.Description.ShouldNotBeNullOrWhiteSpace();
        vm.CuratedRows.Single(r => r.Id == 0x10835005).RecommendedText.ShouldNotBeNull();
    }

    [Fact]
    public void Unknown_value_shows_hex()
    {
        _nv.Values[G][Mystery] = 9;
        var vm = Vm();
        var row = Row(vm, Mystery);
        row.Name.ShouldBe("Unknown setting 0x7EADBEEF");
        row.CurrentText.ShouldBe("0x00000009");
    }

    [Fact]
    public void Unavailable_driver_shows_reason_and_no_rows()
    {
        _nv.Enabled = false;
        var vm = Vm();
        vm.IsAvailable.ShouldBeFalse();
        vm.ExploreRows.ShouldBeEmpty();
    }

    public void Dispose() => _w.Dispose();
}
