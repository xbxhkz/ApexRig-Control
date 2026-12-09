using ApexRig.App.Intel;
using ApexRig.App.Tests.Presets;
using ApexRig.Core.Dynamic;
using ApexRig.Core.Engine;
using ApexRig.Core.Intel;
using ApexRig.Core.Tests.Fakes;
using static ApexRig.Core.Platform.IntelFeature;

namespace ApexRig.App.Tests.Intel;

public sealed class IntelGamesTests : IDisposable
{
    private readonly FakeIntelSettings _intel = new();
    private readonly FakeIntelAdapter _adapter = new();
    private readonly FakeFiles _files = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("apexrig-intel-games-").FullName;
    private TestWorld _w = null!;

    private IntelViewModel Vm()
    {
        var source = new IntelTweakSource(_intel, _adapter, IntelCatalog.LoadCurated(), IntelCatalog.LoadRawNames());
        _w = new TestWorld(_intel, [source]);
        return new IntelViewModel(_w.State, _intel, _adapter, source, _w.Set, _w.Settings, IntelCatalog.LoadCurated(), IntelCatalog.LoadRawNames(),
            IntelCatalog.LoadArcDevices(), new IntelDisplayIds([@"PCI\VEN_8086&DEV_7D67"]), _files);
    }

    public void Dispose()
    {
        _w?.Dispose();
        Directory.Delete(_dir, true);
    }

    private void Advanced() => _w.Settings.Update(s => s with { AdvancedMode = true });

    [Fact]
    public async Task Add_game_normalises_exe()
    {
        _intel.Info[EnduranceGaming] = _intel.Info[EnduranceGaming] with { PerApp = false };
        var vm = Vm();
        Advanced();
        _files.ExeResult = @"C:\Games\Some Game\Game.EXE";
        await vm.AddGameCommand.ExecuteAsync(null);
        vm.SelectedGame.ShouldBe("game.exe");
        vm.GameRows.Select(r => r.Feature).ShouldNotContain(EnduranceGaming);   // per-app features only
        var row = vm.GameRows.Single(r => r.Feature == Anisotropic);
        row.Value = 16;
        vm.StageGameCommand.Execute(row);
        vm.Warning.ShouldBeNull();
        _w.Set.Items.Keys.ShouldContain(IntelTweakSource.GameId("game.exe"));
        vm.ChangedGames.ShouldContain("game.exe");

        _files.ExeResult = @"C:\Games\setup.bat";
        await vm.AddGameCommand.ExecuteAsync(null);
        vm.Warning.ShouldNotBeNull();
        vm.SelectedGame.ShouldBe("game.exe");
    }

    [Fact]
    public void Unlistable_apps_shows_note_and_own_games()
    {
        _intel.CanList = false;
        _intel.PerApp["other.exe"] = new() { [Cmaa] = 1 };   // set by another tool: invisible without a list
        var vm = Vm();
        vm.GameListNote.ShouldBe(IntelViewModel.CantListNote);
        vm.ChangedGames.ShouldBeEmpty();
    }

    [Fact]
    public void Listed_apps_include_other_tool_changes()
    {
        _intel.PerApp["other.exe"] = new() { [Cmaa] = 1 };
        var vm = Vm();
        vm.GameListNote.ShouldBeNull();
        vm.ChangedGames.ShouldBe(["other.exe"]);
    }

    [Fact]
    public async Task Import_rejected_stages_nothing()
    {
        var vm = Vm();
        Advanced();
        var path = Path.Combine(_dir, "amd.json");
        File.WriteAllText(path, """{ "format": "apexrig-amd-profile", "version": 1, "exe": "game.exe", "settings": [] }""");
        _files.OpenResult = path;
        await vm.ImportCommand.ExecuteAsync(null);
        vm.Warning.ShouldNotBeNull();
        _w.Set.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task Import_stages_the_games_settings()
    {
        var vm = Vm();
        Advanced();
        var path = Path.Combine(_dir, "game.json");
        File.WriteAllText(path, IntelProfileExport.Export("game.exe", [new IntelFeatureValue(Anisotropic, 16), new IntelFeatureValue(Cmaa, 1)]));
        _files.OpenResult = path;
        await vm.ImportCommand.ExecuteAsync(null);
        _w.Set.Items.Keys.ShouldContain(IntelTweakSource.GameId("game.exe"));
        vm.SelectedGame.ShouldBe("game.exe");
        vm.Warning.ShouldNotBeNull().ShouldContain("Staged 2 settings");
    }

    [Fact]
    public async Task Export_writes_the_games_own_values()
    {
        _intel.Global[Anisotropic] = 2;
        _intel.PerApp["game.exe"] = new() { [Anisotropic] = 16 };
        var vm = Vm();
        vm.SelectedGame = "game.exe";
        await vm.ExportCommand.ExecuteAsync(null);
        var saved = _files.Saved.ShouldNotBeNull();
        saved.Name.ShouldBe("game.exe.apexrig-intel.json");
        IntelProfileExport.Import(saved.Content, _ => true).Settings.ShouldBe([new IntelFeatureValue(Anisotropic, 16)]);
    }
}
