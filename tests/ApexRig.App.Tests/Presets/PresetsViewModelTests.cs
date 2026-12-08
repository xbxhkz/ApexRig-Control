using ApexRig.App.Apply;
using ApexRig.App.Presets;
using ApexRig.App.Tests.Apply;
using ApexRig.Core.Catalog;
using ApexRig.Core.Engine;
using ApexRig.Core.Journal;
using ApexRig.Core.Presets;
using ApexRig.Core.Tests.Fakes;
using static ApexRig.Core.Tests.Fakes.TweakBuilder;

namespace ApexRig.App.Tests.Presets;

public sealed class FakeFiles : IFileDialogs
{
    public string? OpenResult { get; set; }
    public string? PromptResult { get; set; } = "My Setup";
    public (string Name, string Content)? Saved { get; private set; }
    public Task<string?> OpenJson() => Task.FromResult(OpenResult);
    public Task<bool> SaveJson(string suggestedName, string content) { Saved = (suggestedName, content); return Task.FromResult(true); }
    public Task<string?> PromptText(string title, string label) => Task.FromResult(PromptResult);
    public bool ConfirmResult { get; set; } = true;
    public int Confirms { get; private set; }
    public Task<bool> Confirm(string title, string message) { Confirms++; return Task.FromResult(ConfirmResult); }
    public string? FolderResult { get; set; }
    public Task<string?> PickFolder(string title, string? initial) => Task.FromResult(FolderResult);
    public string? ExeResult { get; set; }
    public Task<string?> OpenExe() => Task.FromResult(ExeResult);
}

public sealed class PresetsViewModelTests : IDisposable
{
    private readonly TestWorld _w = new(Safe("a.a"), Safe("b.b"), Safe("c.c"), Advanced("d.d"), Safe("x.x"));
    private readonly FakeDialogs _dialogs = new();
    private readonly FakeFiles _files = new();
    private readonly string _presetDir = Directory.CreateTempSubdirectory("apexrig-pvm").FullName;
    public void Dispose() { _w.Dispose(); Directory.Delete(_presetDir, true); }

    private static readonly PresetDefinition Gaming = new("preset.gaming", "Gaming", "desc", "Games24", ["a.a", "b.b", "c.c"], true);
    private static readonly PresetDefinition Mixed = new("preset.mixed", "Mixed", "desc", "Star24", ["a.a", "d.d", "c.c"], true);

    private PresetsViewModel Vm() => new(_w.State, new ApplyFlow(_w.State, _w.Executor(), _dialogs),
        new UserPresetStore(_presetDir), _w.Settings, _files, [Gaming, Mixed], _w.Handler);

    private static PresetCardViewModel Card(PresetsViewModel vm, string id) =>
        vm.BuiltIn.Concat(vm.Mine).Single(c => c.Preset.Id == id);

    [Fact]
    public void Builtin_cards_show_progress()
    {
        _w.MarkApplied("a.a");
        _w.State.Refresh();
        var c = Card(Vm(), "preset.gaming");
        c.Progress.Applied.ShouldBe(1);
        c.Progress.Total.ShouldBe(3);
        c.ProgressText.ShouldBe("1 of 3 applied");
        c.ProgressFraction.ShouldBe(1 / 3.0, 1e-9);
    }

    [Fact]
    public async Task Apply_runs_flow_with_only_preset_tweaks_and_leaves_pending()
    {
        _w.MarkApplied("x.x");
        _w.State.Refresh();
        _w.Set.Set("x.x", ChangeKind.Revert);
        var vm = Vm();
        await Card(vm, "preset.gaming").ApplyCommand.ExecuteAsync(null);
        _dialogs.LastResult!.Items.Select(i => i.TweakId).OrderBy(x => x).ShouldBe(["a.a", "b.b", "c.c"]);
        _w.Set.Items.ShouldBe(new Dictionary<string, ChangeKind> { ["x.x"] = ChangeKind.Revert });
    }

    [Fact]
    public void Fully_applied_preset_disables_apply()
    {
        foreach (var id in new[] { "a.a", "b.b", "c.c" }) _w.MarkApplied(id);
        _w.State.Refresh();
        var c = Card(Vm(), "preset.gaming");
        c.IsFullyApplied.ShouldBeTrue();
        c.ProgressText.ShouldBe("Fully applied ✓");
        c.ApplyCommand.CanExecute(null).ShouldBeFalse();
    }

    [Fact]
    public void Tier_text_shows_highest_tier() => Card(Vm(), "preset.mixed").TierText.ShouldBe("Advanced");

    [Fact]
    public async Task SaveCurrent_saves_applied_ids_under_prompted_name()
    {
        _w.MarkApplied("a.a");
        _w.MarkApplied("x.x");
        _w.State.Refresh();
        var vm = Vm();
        await vm.SaveCurrentCommand.ExecuteAsync(null);
        var mine = vm.Mine.Single();
        mine.Preset.Name.ShouldBe("My Setup");
        mine.Preset.TweakIds.OrderBy(x => x).ShouldBe(["a.a", "x.x"]);
    }

    [Fact]
    public async Task SaveCurrent_with_nothing_applied_warns_and_saves_nothing()
    {
        var vm = Vm();
        await vm.SaveCurrentCommand.ExecuteAsync(null);
        vm.Mine.ShouldBeEmpty();
        vm.Warning!.ShouldContain("Nothing is applied");
    }

    [Fact]
    public async Task Import_with_unknown_ids_sets_warning()
    {
        var path = Path.Combine(_presetDir, "..", Guid.NewGuid() + ".json");
        await File.WriteAllTextAsync(path, """{"name":"Shared","tweaks":["a.a","zz.zz"]}""", TestContext.Current.CancellationToken);
        _files.OpenResult = path;
        var vm = Vm();
        await vm.ImportCommand.ExecuteAsync(null);
        vm.Mine.Single().Preset.Name.ShouldBe("Shared");
        vm.Warning!.ShouldContain("zz.zz");
        File.Delete(path);
    }

    [Fact]
    public void Reset_hidden_unless_advanced()
    {
        var vm = Vm();
        vm.ShowResetToDefaults.ShouldBeFalse();
        _w.Settings.Update(s => s with { AdvancedMode = true });
        vm.ShowResetToDefaults.ShouldBeTrue();
    }

    [Fact]
    public async Task Reset_runs_flow_with_ResetToDefault_kinds()
    {
        _w.MarkApplied("a.a");
        _w.State.Refresh();
        var vm = Vm();
        await vm.ResetToDefaultsCommand.ExecuteAsync(null);
        _w.Journal.Entries.ShouldContain(e => e.Kind == JournalKind.Applied && e.Detail == BatchExecutor.ResetDetail && e.TweakId == "a.a");
        _w.Reg.Read(RegHive.Machine, TestWorld.P, "a.a").ShouldBeNull();
    }

    [Fact]
    public async Task Delete_removes_user_card()
    {
        _w.MarkApplied("a.a");
        _w.State.Refresh();
        var vm = Vm();
        await vm.SaveCurrentCommand.ExecuteAsync(null);
        await vm.Mine.Single().DeleteCommand.ExecuteAsync(null);
        _files.Confirms.ShouldBe(1);
        vm.Mine.ShouldBeEmpty();
    }

    [Fact]
    public async Task Export_writes_preset_json()
    {
        _w.MarkApplied("a.a");
        _w.State.Refresh();
        var vm = Vm();
        await vm.SaveCurrentCommand.ExecuteAsync(null);
        await vm.Mine.Single().ExportCommand.ExecuteAsync(null);
        _files.Saved!.Value.Content.ShouldContain("\"a.a\"");
    }

    [Fact]
    public async Task Refresh_updates_progress_after_apply()
    {
        var vm = Vm();
        await Card(vm, "preset.gaming").ApplyCommand.ExecuteAsync(null);
        Card(vm, "preset.gaming").IsFullyApplied.ShouldBeTrue();
    }

    [Fact]
    public async Task Import_of_huge_file_is_refused_before_reading()
    {
        var path = Path.Combine(_presetDir, "..", Guid.NewGuid() + ".json");
        var vm = Vm();
        // Held open exclusively: if the import tried to read the content it would fail with a read error,
        // so a "1 MB" warning proves the size was checked before reading.
        using (var f = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        {
            f.SetLength(2 * 1024 * 1024);
            _files.OpenResult = path;
            await vm.ImportCommand.ExecuteAsync(null);
        }
        vm.Warning!.ShouldContain("1 MB");
        vm.Mine.ShouldBeEmpty();
        File.Delete(path);
    }

    [Fact]
    public async Task Delete_declined_keeps_the_preset()
    {
        _w.MarkApplied("a.a");
        _w.State.Refresh();
        var vm = Vm();
        await vm.SaveCurrentCommand.ExecuteAsync(null);
        _files.ConfirmResult = false;
        await vm.Mine.Single().DeleteCommand.ExecuteAsync(null);
        vm.Mine.Count.ShouldBe(1);
        new UserPresetStore(_presetDir).LoadAll().Presets.Count.ShouldBe(1);
    }
}
