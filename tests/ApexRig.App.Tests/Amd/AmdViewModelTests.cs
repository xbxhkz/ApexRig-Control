using ApexRig.App.Amd;
using ApexRig.App.Tests.Apply;
using ApexRig.Core.Amd;
using ApexRig.Core.Catalog;
using ApexRig.Core.Dynamic;
using ApexRig.Core.Engine;
using ApexRig.Core.Platform;
using ApexRig.Core.Tests.Fakes;

namespace ApexRig.App.Tests.Amd;

public sealed class AmdViewModelTests : IDisposable
{
    private readonly FakeAmdSettings _amd = new();
    private readonly FakeAmdProfiles _profiles = new();
    private readonly FakeAmdAdapter _adapter = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly FakeAmdCards _cards = new();
    private TestWorld _w = null!;
    private AmdTweakSource _source = null!;

    private AmdViewModel Vm(IAmdSettings? settings = null, IAmdProfiles? profiles = null)
    {
        var s = settings ?? _amd;
        _source = new AmdTweakSource(s, profiles ?? _profiles, _adapter, AmdCatalog.LoadCurated(), AmdCatalog.LoadProfileProperties(), AmdCatalog.LoadUmdNames());
        _w = new TestWorld(_amd, _profiles, [_source]);
        return new AmdViewModel(_w.State, s, profiles ?? _profiles, _adapter, _cards, _source, _w.Set, _w.Settings, AmdCatalog.LoadCurated(),
            AmdCatalog.LoadProfileProperties(), AmdCatalog.LoadUmdNames(), _dialogs, new ApexRig.App.Tests.Presets.FakeFiles());
    }

    public void Dispose() => _w?.Dispose();

    private void Advanced() => _w.Settings.Update(s => s with { AdvancedMode = true });

    [Fact]
    public void Unsupported_feature_hidden()
    {
        _amd.Unsupported.Add(AmdFeature.Boost);
        var vm = Vm();
        vm.CuratedRows.Select(r => r.Feature).ShouldNotContain(AmdFeature.Boost);
        vm.CuratedRows.Select(r => r.Feature).ShouldContain(AmdFeature.AntiLag);
        vm.CuratedRows.Single(r => r.Feature == AmdFeature.AntiLag).Title.ShouldBe("Radeon Anti-Lag");
    }

    [Fact]
    public void Editing_needs_advanced()
    {
        var vm = Vm();
        var row = vm.CuratedRows.Single(r => r.Feature == AmdFeature.AntiLag);
        row.IsEditable.ShouldBeFalse();
        row.Fields.Single().Value = 1;
        vm.StageFeatureCommand.Execute(row);
        vm.Warning.ShouldNotBeNullOrWhiteSpace();
        _w.Set.Items.ShouldBeEmpty();
    }

    [Fact]
    public void Curated_edit_stages_feature_request()
    {
        var vm = Vm();
        Advanced();
        var row = vm.CuratedRows.Single(r => r.Feature == AmdFeature.Chill);
        row.IsEditable.ShouldBeTrue();
        row.Fields.Single(f => f.Field == "enabled").Value = 1;
        row.Fields.Single(f => f.Field == "maxFps").Value = 144;
        vm.StageFeatureCommand.Execute(row);
        vm.Warning.ShouldBeNull();
        _w.Set.Items.Keys.ShouldContain(AmdTweakSource.GlobalId(AmdFeature.Chill));
        vm.CuratedRows.Single(r => r.Feature == AmdFeature.Chill).IsPending.ShouldBeTrue();
        _amd.Writes.ShouldBeEmpty();   // staged, not written

        var same = vm.CuratedRows.Single(r => r.Feature == AmdFeature.EnhancedSync);
        vm.StageFeatureCommand.Execute(same);                       // unchanged values: nothing to stage
        vm.Warning.ShouldNotBeNull();
        _w.Set.Items.Keys.ShouldNotContain(AmdTweakSource.GlobalId(AmdFeature.EnhancedSync));
    }

    [Fact]
    public void Restaging_an_applied_value_keeps_it_undoable()
    {
        var vm = Vm();
        Advanced();
        var id = AmdTweakSource.GlobalId(AmdFeature.AntiLag);
        var row = vm.CuratedRows.Single(r => r.Feature == AmdFeature.AntiLag);
        row.Fields.Single().Value = 1;
        vm.StageFeatureCommand.Execute(row);
        _w.Executor().Execute(new BatchPlanner(_w.State.Catalog, _w.State.Status).Plan(_w.Set), RestorePointChoice.Default);
        _w.Set.Clear();
        _w.State.Refresh();
        _amd.State[AmdFeature.AntiLag].Values["enabled"].ShouldBe(1);

        vm.StageFeatureCommand.Execute(vm.CuratedRows.Single(r => r.Feature == AmdFeature.AntiLag));   // unchanged: nothing staged
        vm.Warning.ShouldNotBeNull();
        _w.Set.Items.ShouldBeEmpty();
        _w.State.Catalog.Find(id).ShouldNotBeNull();   // History can still undo it

        _w.Executor().Execute(new BatchPlanner(_w.State.Catalog, _w.State.Status).Plan(new RevertService(_w.Journal).RevertAll()),
            RestorePointChoice.Default);
        _amd.State[AmdFeature.AntiLag].Values["enabled"].ShouldBe(0);
    }

    [Fact]
    public void Explore_binary_text_editable_binary_blob_readonly()
    {
        _adapter.Values.Add(new AmdRawValue("TFQ", new RegistryValue(RegKind.Binary, AmdCatalog.Utf16("0\0"))));
        _adapter.Values.Add(new AmdRawValue("TFQ_DEF", new RegistryValue(RegKind.Binary, AmdCatalog.Utf16("2\0"))));
        _adapter.Values.Add(new AmdRawValue("Blob", new RegistryValue(RegKind.Binary, new byte[] { 0xDE, 0xAD, 0xBE })));
        _adapter.Values.Add(new AmdRawValue("Main3D", new RegistryValue(RegKind.DWord, 3u)));
        var vm = Vm();
        Advanced();

        vm.ExploreRows.Select(r => r.Name).ShouldBe(["Blob", "Main3D", "TFQ"], ignoreOrder: true);   // _DEF siblings feed "Default"
        var tfq = vm.ExploreRows.Single(r => r.Name == "TFQ");
        tfq.IsEditable.ShouldBeTrue();
        tfq.CurrentText.ShouldBe("0");
        tfq.DefaultText.ShouldBe("2");
        tfq.IsChanged.ShouldBeTrue();
        tfq.Title.ShouldStartWith("Texture filtering quality");
        var blob = vm.ExploreRows.Single(r => r.Name == "Blob");
        blob.IsEditable.ShouldBeFalse();
        blob.CurrentText.ShouldBe("DEADBE");

        vm.ChangedOnly = true;
        vm.ExploreRows.ShouldHaveSingleItem().Name.ShouldBe("TFQ");
        vm.ChangedOnly = false;
        vm.Search = "main";
        vm.ExploreRows.ShouldHaveSingleItem().Name.ShouldBe("Main3D");
        vm.Search = "";

        tfq = vm.ExploreRows.Single(r => r.Name == "TFQ");
        tfq.TargetText = "2";
        vm.StageRawCommand.Execute(tfq);
        vm.Warning.ShouldBeNull();
        var id = AmdTweakSource.UmdId("TFQ");
        _w.Set.Items.Keys.ShouldContain(id);
        var action = _w.State.Catalog.Find(id)!.Actions.OfType<RegistrySetAction>().Single();
        action.Value.ShouldBe(new RegistryValue(RegKind.Binary, AmdCatalog.Utf16("2\0")));   // same shape, terminator kept

        var main = vm.ExploreRows.Single(r => r.Name == "Main3D");
        main.TargetText = "not a number";
        vm.StageRawCommand.Execute(main);
        vm.Warning.ShouldNotBeNull();
    }

    [Fact]
    public void Tab_unavailable_shows_reason_others_work()
    {
        var vm = Vm(NoAmdSettings.Instance);
        vm.IsAvailable.ShouldBeTrue();
        vm.CuratedAvailable.ShouldBeFalse();
        vm.CuratedUnavailableReason.ShouldNotBeNullOrWhiteSpace();
        vm.CuratedRows.ShouldBeEmpty();
        vm.GamesAvailable.ShouldBeTrue();
        vm.ExploreAvailable.ShouldBeTrue();
    }

    [Fact]
    public void Page_shows_for_amd_card_without_driver()
    {
        _adapter.IsPresent = false;
        _cards.Cards.Add(new ApexRig.Core.AmdDriver.AmdCard("AMD Radeon RX 9070 XT", @"PCI\VEN_1002&DEV_7550", null));
        var vm = Vm(NoAmdSettings.Instance, NoAmdProfiles.Instance);
        vm.IsAvailable.ShouldBeTrue();
        vm.CuratedAvailable.ShouldBeFalse();
        vm.GamesAvailable.ShouldBeFalse();
        vm.ExploreAvailable.ShouldBeFalse();
        vm.GamesUnavailableReason.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public void No_adapter_is_unavailable()
    {
        _adapter.IsPresent = false;
        Vm().IsAvailable.ShouldBeFalse();
    }

    [Fact]
    public async Task Reset_shader_cache_asks_first()
    {
        var vm = Vm();
        _dialogs.AskAnswer = false;
        await vm.ResetShaderCacheCommand.ExecuteAsync(null);
        _amd.ShaderCacheResets.ShouldBe(0);
        _dialogs.AskAnswer = true;
        await vm.ResetShaderCacheCommand.ExecuteAsync(null);
        _amd.ShaderCacheResets.ShouldBe(1);
    }
}
