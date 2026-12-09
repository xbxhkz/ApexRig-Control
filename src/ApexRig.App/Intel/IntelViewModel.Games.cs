using ApexRig.App.Presets;
using ApexRig.Core.Dynamic;
using ApexRig.Core.Engine;
using ApexRig.Core.Intel;
using ApexRig.Core.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ApexRig.App.Intel;

/// <summary>Games tab: per-game values through IGCL's per-application calls, a changed list, and export/import.</summary>
public sealed partial class IntelViewModel
{
    public const string CantListNote = "Intel's library can't list other games' settings, so only games changed here are shown.";

    private readonly IFileDialogs _files;

    public bool GamesAvailable { get; }
    public string? GamesUnavailableReason { get; }

    /// <summary>Why the changed list may be incomplete, or null when IGCL lists every game with its own settings.</summary>
    [ObservableProperty] public partial string? GameListNote { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<string> ChangedGames { get; private set; } = [];
    [ObservableProperty] public partial string? SelectedGame { get; set; }
    [ObservableProperty] public partial IReadOnlyList<IntelFeatureRow> GameRows { get; private set; } = [];

    partial void OnSelectedGameChanged(string? value) => BuildGameRows();

    [RelayCommand]
    private async Task AddGame()
    {
        Warning = null;
        if (!GamesAvailable) return;
        var path = await _files.OpenExe();
        if (path is null) return;
        try { SelectedGame = IntelExe.Normalize(path); }
        catch (ArgumentException ex) { Warning = ex.Message; }
    }

    [RelayCommand]
    private void OpenGame(string? exe)
    {
        if (!string.IsNullOrEmpty(exe)) SelectedGame = exe;
    }

    [RelayCommand]
    private void StageGame(IntelFeatureRow? row)
    {
        if (row is null || SelectedGame is not { } exe) return;
        Warning = null;
        if (!CanEdit) { Warning = "Changing Intel settings needs Advanced mode."; return; }
        if (row.Problem() is { } problem) { Warning = problem; return; }
        var value = row.Target;
        Stage(IntelTweakSource.GameId(exe), exe, () => _source.RequestGame(exe, row.Feature, value));
    }

    [RelayCommand]
    private async Task Export()
    {
        Warning = null;
        if (!GamesAvailable || SelectedGame is not { } exe) return;
        try { await _files.SaveJson($"{exe}.apexrig-intel.json", IntelProfileExport.Export(exe, GameValues(exe))); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Warning = $"Couldn't export the game's settings: {ex.Message}";
        }
    }

    /// <summary>Stages an exported game's settings into Pending. Nothing is written to the driver directly.</summary>
    [RelayCommand]
    private async Task Import()
    {
        Warning = null;
        if (!GamesAvailable) return;
        if (!CanEdit) { Warning = "Importing Intel settings needs Advanced mode."; return; }
        var path = await _files.OpenJson();
        if (path is null) return;
        string json;
        try
        {
            if (new FileInfo(path).Length > IntelProfileExport.MaxBytes) { Warning = "The file is larger than 1 MB, which is far too big for a profile."; return; }
            json = await File.ReadAllTextAsync(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Warning = $"Couldn't read the file: {ex.Message}"; return; }

        var perApp = PerAppFeatures();
        var result = IntelProfileExport.Import(json, perApp.Contains);
        if (result.Error is not null) { Warning = result.Error; return; }
        var exe = result.Exe!;
        var requested = 0;
        var refused = 0;
        foreach (var s in result.Settings)
        {
            try { _source.RequestGame(exe, s.Feature, s.Value); requested++; }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { refused++; }
        }
        var id = IntelTweakSource.GameId(exe);
        if (requested > 0) Stage(id, exe, () => { });
        SelectedGame = exe;
        var staged = _pending.Items.ContainsKey(id) ? requested : 0;
        var skipped = result.Skipped + refused;
        Warning = $"Staged {staged} setting{(staged == 1 ? "" : "s")} for {exe} in Pending."
                  + (skipped > 0 ? $" {skipped} unknown or unsupported setting{(skipped == 1 ? " was" : "s were")} left out." : "");
    }

    private HashSet<IntelFeature> PerAppFeatures() => [.. _intel.Supported().Where(i => i.PerApp).Select(i => i.Feature)];

    private void ReloadGames()
    {
        ChangedGames = GamesAvailable ? FindChangedGames() : [];
        BuildGameRows();
    }

    private void UpdateGamesPending()
    {
        ChangedGames = GamesAvailable ? FindChangedGames() : [];
        var pending = SelectedGame is { } exe && _pending.Items.ContainsKey(IntelTweakSource.GameId(exe));
        foreach (var r in GameRows) r.IsPending = pending;
    }

    /// <summary>Games with an applied or pending ApexRig change, plus every game with its own settings when IGCL can list them.</summary>
    private List<string> FindChangedGames()
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var exe in _source.RequestedGames())
        {
            var id = IntelTweakSource.GameId(exe);
            if (_pending.Items.ContainsKey(id) || _state.Status.TryGetValue(id, out var s) && s.State == TweakState.Applied) result.Add(exe);
        }
        var listed = _intel.Apps();
        GameListNote = listed is null ? CantListNote : null;
        if (listed is not null) result.UnionWith(listed);
        return [.. result.Order(StringComparer.Ordinal)];
    }

    private void BuildGameRows()
    {
        if (!GamesAvailable || SelectedGame is not { } exe) { GameRows = []; return; }
        var supported = _intel.Supported().Where(i => i.PerApp).ToDictionary(i => i.Feature);
        var requests = _source.GameRequests(exe);
        var id = IntelTweakSource.GameId(exe);
        var applied = _state.Status.TryGetValue(id, out var st) && st.State == TweakState.Applied;
        var pending = _pending.Items.ContainsKey(id);
        var rows = new List<IntelFeatureRow>();
        foreach (var c in _curated)
        {
            if (!supported.TryGetValue(c.Feature, out var info)) continue;
            int current;
            try { current = _intel.Read(c.Feature, exe); }
            catch (InvalidOperationException ex) { Warning = $"Couldn't read {exe}'s {c.Title}: {ex.Message}"; continue; }
            rows.Add(Row(c, info, current, requests.TryGetValue(c.Feature, out var r) ? r : current,
                applied && requests.ContainsKey(c.Feature), pending));
        }
        GameRows = rows;
    }

    /// <summary>The game's own values: per-game features whose value for the game differs from the system-wide one.</summary>
    private List<IntelFeatureValue> GameValues(string exe)
    {
        var result = new List<IntelFeatureValue>();
        foreach (var f in PerAppFeatures().Order())
        {
            var own = _intel.Read(f, exe);
            if (own != _intel.Read(f, null)) result.Add(new IntelFeatureValue(f, own));
        }
        return result;
    }
}
