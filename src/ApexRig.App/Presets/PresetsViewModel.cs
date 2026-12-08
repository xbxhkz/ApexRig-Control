using System.Collections.ObjectModel;
using ApexRig.App.Apply;
using ApexRig.App.Services;
using ApexRig.Core.Engine;
using ApexRig.Core.Presets;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ApexRig.App.Presets;

public interface IFileDialogs
{
    Task<string?> OpenJson();
    Task<bool> SaveJson(string suggestedName, string content);
    Task<string?> PromptText(string title, string label);
    Task<bool> Confirm(string title, string message);

    /// <returns>null when the user cancels.</returns>
    Task<string?> PickFolder(string title, string? initial);

    /// <summary>Picks a program (.exe), e.g. a game for the AMD Games tab.</summary>
    /// <returns>null when the user cancels.</returns>
    Task<string?> OpenExe();
}

/// <summary>
/// Presets page. Every preset (and the Windows Defaults reset) runs as its own batch through ApplyFlow, so it
/// never includes — or disturbs — what's in the Pending bar (Phase 2 spec §7.4).
/// </summary>
public sealed partial class PresetsViewModel : ObservableObject
{
    private readonly CatalogState _state;
    private readonly ApplyFlow _flow;
    private readonly UserPresetStore _store;
    private readonly SettingsStore _settings;
    private readonly IFileDialogs _files;
    private readonly IActionHandler _handler;

    public PresetsViewModel(CatalogState state, ApplyFlow flow, UserPresetStore store, SettingsStore settings,
        IFileDialogs files, IReadOnlyList<PresetDefinition> builtIn, IActionHandler handler)
    {
        _state = state;
        _flow = flow;
        _store = store;
        _settings = settings;
        _files = files;
        _handler = handler;

        foreach (var p in builtIn) BuiltIn.Add(new PresetCardViewModel(p, ApplyAsync));
        LoadMine();
        UpdateAll();
        ShowResetToDefaults = settings.Current.AdvancedMode;

        state.Refreshed += (_, _) => UpdateAll();
        settings.Changed += (_, s) => ShowResetToDefaults = s.AdvancedMode;
    }

    public ObservableCollection<PresetCardViewModel> BuiltIn { get; } = [];
    public ObservableCollection<PresetCardViewModel> Mine { get; } = [];

    [ObservableProperty] public partial bool ShowResetToDefaults { get; private set; }
    [ObservableProperty] public partial string? Warning { get; private set; }

    [RelayCommand]
    private async Task SaveCurrent()
    {
        Warning = null;
        var applied = _state.BaseCatalog.Tweaks.Where(t => _state.Status.TryGetValue(t.Id, out var s) && s.State == TweakState.Applied)
            .Select(t => t.Id).ToList();
        if (applied.Count == 0) { Warning = "Nothing is applied yet, so there's nothing to save as a preset."; return; }
        var name = await _files.PromptText("Save current setup as preset", "Preset name");
        if (string.IsNullOrWhiteSpace(name)) return;
        _store.Save(name, $"Saved from this PC ({applied.Count} tweaks).", applied);
        LoadMine();
        UpdateAll();
    }

    [RelayCommand]
    private async Task Import()
    {
        Warning = null;
        var path = await _files.OpenJson();
        if (path is null) return;
        string json;
        try
        {
            // Check the size before reading: the elevated app must never pull a huge file into memory.
            if (new FileInfo(path).Length > UserPresetStore.MaxImportChars)
            {
                Warning = "The file is larger than 1 MB, which is far too big for a preset.";
                return;
            }
            json = await File.ReadAllTextAsync(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Warning = $"Couldn't read the file: {ex.Message}"; return; }

        var result = _store.Import(json, _state.BaseCatalog);
        if (result.Error is not null) { Warning = result.Error; return; }
        if (result.UnknownIds.Count > 0)
            Warning = $"Imported \"{result.Preset!.Name}\". These tweaks aren't in this version and were left out: {string.Join(", ", result.UnknownIds)}.";
        LoadMine();
        UpdateAll();
    }

    [RelayCommand]
    private async Task ResetToDefaults()
    {
        var set = WindowsDefaults.Build(_state.BaseCatalog, _state.Status, _handler);
        if (set.Items.Count == 0) { Warning = "Every ApexRig tweak is already at its Windows default."; return; }
        await _flow.RunAsync(set);
    }

    private async Task ApplyAsync(PresetCardViewModel card)
    {
        Warning = null;
        var set = PresetStaging.Stage(card.Preset, _state.BaseCatalog, _state.Status);
        if (set.Items.Count == 0) return;
        await _flow.RunAsync(set);
    }

    private async Task ExportAsync(PresetCardViewModel card) =>
        await _files.SaveJson(card.Preset.Name + ".apexrig-preset.json", _store.Export(card.Preset));

    private async Task DeleteAsync(PresetCardViewModel card)
    {
        Warning = null;
        if (!await _files.Confirm("Delete preset", $"Delete \"{card.Preset.Name}\"? This can't be undone. Tweaks it applied stay applied."))
            return;
        try
        {
            _store.Delete(card.Preset.Id);
            Mine.Remove(card);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Warning = $"Couldn't delete the preset: {ex.Message}";
        }
    }

    private void LoadMine()
    {
        var load = _store.LoadAll();
        Mine.Clear();
        foreach (var p in load.Presets) Mine.Add(new PresetCardViewModel(p, ApplyAsync, ExportAsync, DeleteAsync));
        if (load.SkippedFiles.Count > 0)
            Warning = $"Some saved presets couldn't be read and were skipped: {string.Join(", ", load.SkippedFiles)}.";
    }

    private void UpdateAll()
    {
        foreach (var c in BuiltIn.Concat(Mine)) c.Update(_state.BaseCatalog, _state.Status);
    }
}
