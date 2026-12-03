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
    private const uint Hidden = 0x000858F7;     // Profile Inspector only (Antialiasing Fix (DX9); 1 = Off)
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
        hidden.Name.ShouldBe("Antialiasing Fix (DX9)");
        hidden.IsChanged.ShouldBeTrue();
        hidden.SetByApexRig.ShouldBeFalse();
        hidden.CurrentText.ShouldBe("Off");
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
    public void Unset_text_setting_row_not_editable()
    {
        Advanced();
        _nv.Available.Add(new NvidiaAvailableSetting(0x10354FF8, "List of Universal GPU ids", [], NvidiaSettingType.String));
        Row(Vm(), 0x10354FF8).IsEditable.ShouldBeFalse();
    }

    [Fact]
    public async Task Import_skips_text_settings()
    {
        Advanced();
        _nv.Available.Add(new NvidiaAvailableSetting(0x10354FF8, "List of Universal GPU ids", [], NvidiaSettingType.String));
        var file = Path.Combine(Path.GetTempPath(), $"apexrig-nv-import-{Guid.NewGuid():N}.json");
        File.WriteAllText(file, """
            {"format":"apexrig-nvidia-profile","version":1,"profile":"Base Profile","settings":[{"id":"0x10354FF8","value":1}]}
            """);
        try
        {
            _files.OpenResult = file;
            var vm = Vm();
            await vm.ImportCommand.ExecuteAsync(null);
            _w.Set.Items.ShouldBeEmpty();
        }
        finally { File.Delete(file); }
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
    public void Explore_rows_carry_help_summary()
    {
        const uint ShaderCache = 0x00198FFF;
        _nv.Values[G][ShaderCache] = 1;
        var vm = Vm();
        Row(vm, ShaderCache).Summary.ShouldBe(NvidiaSettingHelp.LoadEmbedded()[ShaderCache]);
        // Curated settings have concept-first help too, and a help entry wins over the curated description.
        Row(vm, Pstate).Summary.ShouldBe(NvidiaSettingHelp.LoadEmbedded()[Pstate]);
    }

    [Fact]
    public void Explore_summary_shows_up_to_three_lines()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ApexRig.sln"))) dir = dir.Parent;
        var xaml = File.ReadAllText(Path.Combine(dir!.FullName, "src", "ApexRig.App", "Pages", "NvidiaPage.xaml"));
        var start = xaml.IndexOf("<TextBlock Text=\"{Binding Summary}\"", StringComparison.Ordinal);
        start.ShouldBeGreaterThanOrEqualTo(0);
        var block = xaml[start..xaml.IndexOf("/>", start, StringComparison.Ordinal)];
        block.ShouldContain("LineHeight=\"16\"");
        block.ShouldContain("MaxHeight=\"48\"");   // three lines; the full text is in the tooltip
    }

    [Fact]
    public void Unknown_setting_gets_undocumented_line()
    {
        _nv.Values[G][Mystery] = 9;
        Row(Vm(), Mystery).Summary.ShouldBe(NvidiaSettingHelp.Undocumented);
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

    [Fact]
    public void Game_search_filters_and_caps_at_200()
    {
        for (var i = 0; i < 300; i++) _nv.Values[$"Game {i:D3}"] = [];
        var vm = Vm();
        vm.GameSearch = "game 1";
        vm.GameResults.Count.ShouldBe(100);
        vm.GameResults.ShouldAllBe(p => p.Name.StartsWith("Game 1"));
        vm.GameSearch = "game";
        vm.GameResults.Count.ShouldBe(200);
        vm.GameSearch = "cyberpunk";
        vm.GameResults.ShouldHaveSingleItem().Name.ShouldBe("Cyberpunk 2077");
    }

    [Fact]
    public async Task Changed_games_scan_runs_in_background()
    {
        _nv.Values["Cyberpunk 2077"][Hidden] = 1;     // differs from default 0
        _nv.Values["Quiet Game"] = new() { [Hidden] = 0 };   // set, but to the default
        var vm = Vm();
        vm.ChangedGames.ShouldBeEmpty();
        var scan = vm.LoadChangedGamesCommand.ExecuteAsync(null);
        await scan;
        vm.ChangedGamesLoading.ShouldBeFalse();
        vm.ChangedGames.ShouldBe(["Base Profile", "Cyberpunk 2077"], ignoreOrder: true);
    }

    [Fact]
    public void Open_game_switches_explore_profile()
    {
        _nv.Values["Cyberpunk 2077"][Pstate] = 1;
        var vm = Vm();
        vm.OpenGameCommand.Execute("Cyberpunk 2077");
        vm.SelectedProfile.ShouldBe("Cyberpunk 2077");
        Row(vm, Pstate).CurrentText.ShouldBe("Prefer maximum performance");
    }

    [Fact]
    public async Task Export_saves_changed_settings_of_selected_profile()
    {
        var vm = Vm();
        await vm.ExportCommand.ExecuteAsync(null);
        _files.Saved.ShouldNotBeNull();
        _files.Saved!.Value.Name.ShouldBe("Base Profile.apexrig-nvidia.json");
        var r = NvidiaProfileExport.Import(_files.Saved.Value.Content, _ => true);
        r.Settings.ShouldBe([(Hidden, 1u)]);
    }

    [Fact]
    public async Task Import_stages_into_pending_not_direct()
    {
        Advanced();
        var file = Path.Combine(Path.GetTempPath(), $"apexrig-nv-import-{Guid.NewGuid():N}.json");
        File.WriteAllText(file, """
            {"format":"apexrig-nvidia-profile","version":1,"profile":"Cyberpunk 2077",
             "settings":[{"id":"0x1057EB71","value":1},{"id":"0x7EADBEEF","value":3}]}
            """);
        try
        {
            _files.OpenResult = file;
            var vm = Vm();
            await vm.ImportCommand.ExecuteAsync(null);
            _w.Set.Items.Keys.ShouldBe([NvidiaTweakSource.IdFor("Cyberpunk 2077", Pstate)]);
            _nv.Calls.ShouldBeEmpty();
            vm.Warning.ShouldNotBeNull();
            vm.Warning.ShouldContain("1");     // one entry skipped
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task Import_requires_advanced_mode()
    {
        _files.OpenResult = "C:\nope.json";
        var vm = Vm();
        await vm.ImportCommand.ExecuteAsync(null);
        _w.Set.Items.ShouldBeEmpty();
        vm.Warning.ShouldNotBeNull();
    }

    public void Dispose() => _w.Dispose();
}
