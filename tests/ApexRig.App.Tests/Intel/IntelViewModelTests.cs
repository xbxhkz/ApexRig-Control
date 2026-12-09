using System.ComponentModel;
using System.Text;
using ApexRig.App.Intel;
using ApexRig.App.Shell;
using ApexRig.Core.Catalog;
using ApexRig.Core.Dynamic;
using ApexRig.Core.Intel;
using ApexRig.Core.Platform;
using ApexRig.Core.Tests.Fakes;
using static ApexRig.Core.Platform.IntelFeature;

namespace ApexRig.App.Tests.Intel;

public sealed class IntelViewModelTests : IDisposable
{
    private const string IntelIgpu = @"PCI\VEN_8086&DEV_7D67&SUBSYS_00000000";
    private const string NvidiaDgpu = @"PCI\VEN_10DE&DEV_2C58&SUBSYS_00000000";
    private const string ArcB580 = @"PCI\VEN_8086&DEV_E20B&SUBSYS_00000000";

    private readonly FakeIntelSettings _intel = new();
    private readonly FakeIntelAdapter _adapter = new();
    private TestWorld _w = null!;
    private IntelTweakSource _source = null!;

    private IntelViewModel Vm(IIntelSettings? settings = null, string[]? displays = null)
    {
        var s = settings ?? _intel;
        _source = new IntelTweakSource(s, _adapter, IntelCatalog.LoadCurated(), IntelCatalog.LoadRawNames());
        _w = new TestWorld(_intel, [_source]);
        return new IntelViewModel(_w.State, s, _adapter, _source, _w.Set, _w.Settings, IntelCatalog.LoadCurated(), IntelCatalog.LoadRawNames(),
            IntelCatalog.LoadArcDevices(), new IntelDisplayIds(displays ?? [IntelIgpu]), new ApexRig.App.Tests.Presets.FakeFiles());
    }

    public void Dispose() => _w?.Dispose();

    private void Advanced() => _w.Settings.Update(s => s with { AdvancedMode = true });

    [Fact]
    public void Unsupported_feature_hidden()
    {
        _intel.Unsupported.Add(FrameGeneration);
        var vm = Vm();
        vm.CuratedRows.Select(r => r.Feature).ShouldNotContain(FrameGeneration);
        vm.CuratedRows.Single(r => r.Feature == Anisotropic).Title.ShouldBe("Anisotropic filtering");
    }

    [Fact]
    public void Editor_follows_the_feature_kind()
    {
        _intel.Info[LowLatency] = _intel.Info[LowLatency] with { Choices = [0, 1], Max = 1 };
        _intel.Info[Anisotropic] = _intel.Info[Anisotropic] with { Choices = [0, 2, 4, 8, 16], Max = 16 };
        _intel.Info[SharpeningFilter] = _intel.Info[SharpeningFilter] with { Max = 100 };
        _intel.Info[GamingFlipModes] = _intel.Info[GamingFlipModes] with { Choices = [1, 4, 8], IsFlags = true };
        var rows = Vm().CuratedRows.ToDictionary(r => r.Feature);
        rows[LowLatency].Kind.ShouldBe(IntelEditorKind.Toggle);
        rows[Anisotropic].Kind.ShouldBe(IntelEditorKind.Choice);
        rows[Anisotropic].Options.Single(o => o.Value == 16).Label.ShouldBe("16x");
        rows[SharpeningFilter].Kind.ShouldBe(IntelEditorKind.Range);
        rows[SharpeningFilter].RangeText.ShouldBe("0–100");
        rows[GamingFlipModes].Kind.ShouldBe(IntelEditorKind.Flags);
        rows[GamingFlipModes].Flags.Select(f => f.Value).ShouldBe([1, 4, 8]);
        rows[GamingFlipModes].Flags[1].IsChecked = true;
        rows[GamingFlipModes].Flags[2].IsChecked = true;
        rows[GamingFlipModes].Target.ShouldBe(12);
    }

    [Fact]
    public void Editing_needs_advanced()
    {
        var vm = Vm();
        var row = vm.CuratedRows.Single(r => r.Feature == Cmaa);
        row.IsEditable.ShouldBeFalse();
        row.Value = 1;
        vm.StageFeatureCommand.Execute(row);
        vm.Warning.ShouldNotBeNullOrWhiteSpace();
        _w.Set.Items.ShouldBeEmpty();
    }

    [Fact]
    public void Curated_edit_stages_feature_request()
    {
        _intel.Info[SharpeningFilter] = _intel.Info[SharpeningFilter] with { Max = 100 };
        var vm = Vm();
        Advanced();
        var row = vm.CuratedRows.Single(r => r.Feature == SharpeningFilter);
        row.IsEditable.ShouldBeTrue();
        row.Value = 101;
        vm.StageFeatureCommand.Execute(row);
        vm.Warning.ShouldNotBeNull();                               // out of range: refused before staging
        _w.Set.Items.ShouldBeEmpty();

        row.Value = 60;
        vm.StageFeatureCommand.Execute(row);
        vm.Warning.ShouldBeNull();
        _w.Set.Items.Keys.ShouldContain(IntelTweakSource.GlobalId(SharpeningFilter));
        vm.CuratedRows.Single(r => r.Feature == SharpeningFilter).IsPending.ShouldBeTrue();
        _intel.Calls.ShouldNotContain(c => c.StartsWith("write", StringComparison.Ordinal));   // staged, not written

        var same = vm.CuratedRows.Single(r => r.Feature == Cmaa);
        vm.StageFeatureCommand.Execute(same);                       // unchanged value: nothing to stage
        vm.Warning.ShouldNotBeNull();
        _w.Set.Items.Keys.ShouldNotContain(IntelTweakSource.GlobalId(Cmaa));
    }

    [Fact]
    public void Explore_binary_text_editable_blob_readonly()
    {
        _adapter.Raw.Add(new IntelRawValue("TextBlob", new RegistryValue(RegKind.Binary, Encoding.Unicode.GetBytes("abc\0"))));
        _adapter.Raw.Add(new IntelRawValue("Blob", new RegistryValue(RegKind.Binary, new byte[] { 1, 2, 3 })));
        _adapter.Raw.Add(new IntelRawValue("Number", new RegistryValue(RegKind.DWord, 5u)));
        var vm = Vm();
        Advanced();
        var rows = vm.ExploreRows.ToDictionary(r => r.Name);
        rows["TextBlob"].IsEditable.ShouldBeTrue();
        rows["TextBlob"].CurrentText.ShouldBe("abc");
        rows["Blob"].IsEditable.ShouldBeFalse();
        rows["Blob"].CurrentText.ShouldBe("010203");
        rows["Number"].TargetText = "0x10";
        vm.StageRawCommand.Execute(rows["Number"]);
        vm.Warning.ShouldBeNull();
        _w.Set.Items.Keys.ShouldContain(IntelTweakSource.RawId("Number"));

        vm.Search = "blob";
        vm.ExploreRows.Select(r => r.Name).ShouldBe(["Blob", "TextBlob"]);
    }

    [Fact]
    public void Tab_unavailable_shows_reason_others_work()
    {
        _adapter.Raw.Add(new IntelRawValue("Number", new RegistryValue(RegKind.DWord, 5u)));
        var vm = Vm(NoIntelSettings.Instance);
        vm.CuratedAvailable.ShouldBeFalse();
        vm.CuratedUnavailableReason.ShouldNotBeNullOrWhiteSpace();
        vm.CuratedRows.ShouldBeEmpty();
        vm.ExploreAvailable.ShouldBeTrue();
        vm.ExploreRows.Single().Name.ShouldBe("Number");
    }

    [Fact]
    public void Nav_shows_intel_when_switch_on()
    {
        var vm = Vm(displays: [IntelIgpu, NvidiaDgpu]);
        vm.IsAvailable.ShouldBeFalse();                             // hybrid laptop: hidden by default
        var raised = new List<string?>();
        ((INotifyPropertyChanged)vm).PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        _w.Settings.Update(s => s with { ShowIntelPage = true });
        raised.ShouldContain(nameof(IntelViewModel.IsAvailable));
        vm.IsAvailable.ShouldBeTrue();
        ShellNavigation.MainFor(true, false, vm.IsAvailable).ShouldContain(n => n.Label == "Intel");
        _w.Settings.Update(s => s with { ShowIntelPage = false });
        vm.IsAvailable.ShouldBeFalse();
    }

    [Fact]
    public void Shown_automatically_for_arc_or_intel_only()
    {
        Vm(displays: [IntelIgpu]).IsAvailable.ShouldBeTrue();
        _w.Dispose();
        Vm(displays: [ArcB580, NvidiaDgpu]).IsAvailable.ShouldBeTrue();
        _w.Dispose();
        _adapter.IsPresent = false;
        Vm(NoIntelSettings.Instance, [IntelIgpu]).IsAvailable.ShouldBeFalse();   // nothing works: no page
    }
}
