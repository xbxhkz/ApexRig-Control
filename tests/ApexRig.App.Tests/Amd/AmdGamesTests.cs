using ApexRig.App.Amd;
using ApexRig.App.Tests.Apply;
using ApexRig.App.Tests.Presets;
using ApexRig.Core.Amd;
using ApexRig.Core.Dynamic;
using ApexRig.Core.Platform;
using ApexRig.Core.Tests.Fakes;

namespace ApexRig.App.Tests.Amd;

public sealed class AmdGamesTests : IDisposable
{
    private readonly FakeAmdSettings _amd = new();
    private readonly FakeAmdProfiles _profiles = new();
    private readonly FakeAmdAdapter _adapter = new();
    private readonly FakeFiles _files = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("apexrig-amd-games").FullName;
    private TestWorld _w = null!;

    private AmdViewModel Vm(IReadOnlyList<AmdProfileProperty>? properties = null)
    {
        var props = properties ?? AmdCatalog.LoadProfileProperties();
        var source = new AmdTweakSource(_amd, _profiles, _adapter, AmdCatalog.LoadCurated(), props, AmdCatalog.LoadUmdNames());
        _w = new TestWorld(_amd, _profiles, [source]);
        return new AmdViewModel(_w.State, _amd, _profiles, _adapter, new FakeAmdCards(), source, _w.Set, _w.Settings, AmdCatalog.LoadCurated(),
            props, AmdCatalog.LoadUmdNames(), new FakeDialogs(), _files);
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
        var vm = Vm();
        Advanced();
        _files.ExeResult = @"C:\Games\Cyber\Game.EXE";
        await vm.AddGameCommand.ExecuteAsync(null);
        vm.SelectedGame.ShouldBe("game.exe");
        vm.GameSettingsKnown.ShouldBeTrue();
        vm.GameRows.Select(r => (r.Feature, r.Field)).ShouldBe(
            [(AmdFeature.AnisotropicFiltering, "level"), (AmdFeature.Tessellation, "mode")], ignoreOrder: true);

        var af = vm.GameRows.Single(r => r.Feature == AmdFeature.AnisotropicFiltering);
        af.CurrentText.ShouldBe("Driver default");
        af.Target = af.Options.Single(o => o.Value == 16);
        vm.StageGameCommand.Execute(af);
        vm.Warning.ShouldBeNull();
        _w.Set.Items.Keys.ShouldContain(AmdTweakSource.GameId("game.exe"));
        vm.ChangedGames.ShouldContain("game.exe");   // pending counts as changed
        _profiles.All.ShouldBeEmpty();                // nothing written until applied
    }

    [Fact]
    public async Task No_known_properties_shows_note()
    {
        var vm = Vm([]);
        vm.GameSettingsKnown.ShouldBeFalse();
        vm.GameNote.ShouldBe("No per-game settings are known yet.");
        _files.ExeResult = @"C:\x\game.exe";
        await vm.AddGameCommand.ExecuteAsync(null);
        vm.GameRows.ShouldBeEmpty();
    }

    [Fact]
    public async Task Import_rejected_stages_nothing()
    {
        var vm = Vm();
        Advanced();
        var path = Path.Combine(_dir, "nv.json");
        File.WriteAllText(path, """{ "format": "apexrig-nvidia-profile", "version": 1, "profile": "Base Profile", "settings": [] }""");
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
        File.WriteAllText(path, AmdProfileExport.Export("game.exe", [(AmdFeature.Tessellation, "mode", 2), (AmdFeature.Chill, "maxFps", 144)]));
        _files.OpenResult = path;
        await vm.ImportCommand.ExecuteAsync(null);
        _w.Set.Items.Keys.ShouldContain(AmdTweakSource.GameId("game.exe"));
        vm.Warning.ShouldNotBeNull().ShouldContain("1 unknown");
    }

    [Fact]
    public void Changed_list_includes_other_tool_changes()
    {
        _profiles.Add("Other", false, "other.exe").Properties["AnisoDegree"] = "8";
        _profiles.Add("Clean", false, "clean.exe").Properties["SomethingElse"] = "1";
        var vm = Vm();
        vm.ChangedGames.ShouldContain("other.exe");
        vm.ChangedGames.ShouldNotContain("clean.exe");
        vm.GameSearch = "oth";
        vm.GameResults.ShouldHaveSingleItem().ShouldBe("other.exe");
        vm.SelectedGame = "other.exe";
        vm.GameRows.Single(r => r.Feature == AmdFeature.AnisotropicFiltering).CurrentText.ShouldBe("8x");
    }

    [Fact]
    public async Task Export_writes_the_games_changed_settings()
    {
        _profiles.Add("Other", false, "other.exe").Properties["AnisoDegree"] = "8";
        var vm = Vm();
        vm.SelectedGame = "other.exe";
        await vm.ExportCommand.ExecuteAsync(null);
        var r = AmdProfileExport.Import(_files.Saved!.Value.Content, (_, _) => true);
        r.Exe.ShouldBe("other.exe");
        r.Settings.ShouldBe([(AmdFeature.AnisotropicFiltering, "level", 8)]);
    }
}
