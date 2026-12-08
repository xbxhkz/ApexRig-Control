using ApexRig.App.Presets;
using ApexRig.Core.Amd;
using ApexRig.Core.Dynamic;
using ApexRig.Core.Engine;
using ApexRig.Core.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ApexRig.App.Amd;

/// <summary>Games tab: per-game settings through ADL application profiles, a changed list, and export/import.</summary>
public sealed partial class AmdViewModel
{
    public const int MaxGameResults = 200;
    public const string NoGameSettingsNote = "No per-game settings are known yet.";

    private readonly IReadOnlyList<AmdProfileProperty> _properties;
    private readonly IFileDialogs _files;

    public bool GameSettingsKnown => _properties.Count > 0;

    /// <summary>Why the Games tab can't edit anything, or null when it can.</summary>
    public string? GameNote => !GamesAvailable ? GamesUnavailableReason : GameSettingsKnown ? null : NoGameSettingsNote;

    [ObservableProperty] public partial string GameSearch { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<string> GameResults { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<string> ChangedGames { get; private set; } = [];
    [ObservableProperty] public partial string? SelectedGame { get; set; }
    [ObservableProperty] public partial IReadOnlyList<AmdGameRow> GameRows { get; private set; } = [];

    partial void OnGameSearchChanged(string value) => FilterGames();
    partial void OnSelectedGameChanged(string? value) => BuildGameRows();

    [RelayCommand]
    private async Task AddGame()
    {
        Warning = null;
        if (!GamesAvailable) return;
        var path = await _files.OpenExe();
        if (path is null) return;
        try { SelectedGame = AmdExe.Normalize(path); }
        catch (ArgumentException ex) { Warning = ex.Message; }
    }

    [RelayCommand]
    private void OpenGame(string? exe)
    {
        if (!string.IsNullOrEmpty(exe)) SelectedGame = exe;
    }

    [RelayCommand]
    private void StageGame(AmdGameRow? row)
    {
        if (row is null || SelectedGame is not { } exe) return;
        Warning = null;
        if (!CanEdit) { Warning = "Changing AMD settings needs Advanced mode."; return; }
        if (row.Target is not { } target) { Warning = "Pick a value first."; return; }
        Stage(AmdTweakSource.GameId(exe), exe, () => _source.RequestGame(exe, row.Feature, row.Field, target.Value));
    }

    [RelayCommand]
    private void StageGameReset(AmdGameRow? row)
    {
        if (row is null || SelectedGame is not { } exe) return;
        Warning = null;
        if (!CanEdit) { Warning = "Changing AMD settings needs Advanced mode."; return; }
        Stage(AmdTweakSource.GameId(exe), exe, () => _source.RequestGameReset(exe, row.Feature, row.Field));
    }

    [RelayCommand]
    private async Task Export()
    {
        Warning = null;
        if (!GamesAvailable || SelectedGame is not { } exe) return;
        try { await _files.SaveJson($"{exe}.apexrig-amd.json", AmdProfileExport.Export(exe, GameValues(exe))); }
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
        if (!CanEdit) { Warning = "Importing AMD settings needs Advanced mode."; return; }
        var path = await _files.OpenJson();
        if (path is null) return;
        string json;
        try
        {
            if (new FileInfo(path).Length > AmdProfileExport.MaxBytes) { Warning = "The file is larger than 1 MB, which is far too big for a profile."; return; }
            json = await File.ReadAllTextAsync(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Warning = $"Couldn't read the file: {ex.Message}"; return; }

        var result = AmdProfileExport.Import(json, (f, field) => _properties.Any(p => p.Feature == f && p.Field == field));
        if (result.Error is not null) { Warning = result.Error; return; }
        var exe = result.Exe!;
        var requested = 0;
        var refused = 0;
        foreach (var (feature, field, value) in result.Settings)
        {
            try { _source.RequestGame(exe, feature, field, value); requested++; }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { refused++; }
        }
        var id = AmdTweakSource.GameId(exe);
        if (requested > 0) Stage(id, exe, () => { });
        SelectedGame = exe;
        var staged = _pending.Items.ContainsKey(id) ? requested : 0;
        var skipped = result.Skipped + refused;
        Warning = $"Staged {staged} setting{(staged == 1 ? "" : "s")} for {exe} in Pending."
                  + (skipped > 0 ? $" {skipped} unknown or unsupported setting{(skipped == 1 ? " was" : "s were")} left out." : "");
    }

    private void ReloadGames()
    {
        ChangedGames = GamesAvailable ? FindChangedGames() : [];
        FilterGames();
        BuildGameRows();
    }

    private void UpdateGamesPending()
    {
        ChangedGames = GamesAvailable ? FindChangedGames() : [];
        var pending = SelectedGame is { } exe && _pending.Items.ContainsKey(AmdTweakSource.GameId(exe));
        foreach (var r in GameRows) r.IsPending = pending;
    }

    /// <summary>Games with an applied or pending ApexRig change, plus games whose profile sets a known per-game property.</summary>
    private List<string> FindChangedGames()
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var exe in _source.RequestedGames())
        {
            var id = AmdTweakSource.GameId(exe);
            if (_pending.Items.ContainsKey(id) || _state.Status.TryGetValue(id, out var s) && s.State == TweakState.Applied) result.Add(exe);
        }
        try
        {
            foreach (var p in Profiles.Profiles())
                if (_properties.Any(k => Profiles.ReadProperty(p.Name, k.Property) is not null))
                    result.UnionWith(p.Executables);
        }
        catch (InvalidOperationException ex) { Warning = $"Couldn't read AMD game profiles: {ex.Message}"; }
        return [.. result.Order(StringComparer.Ordinal)];
    }

    private void FilterGames()
    {
        if (!GamesAvailable || string.IsNullOrWhiteSpace(GameSearch)) { GameResults = []; return; }
        var q = GameSearch.Trim();
        IEnumerable<(string Exe, string Profile)> all;
        try { all = Profiles.Profiles().SelectMany(p => p.Executables.Select(e => (Exe: e, Profile: p.Name))).ToList(); }
        catch (InvalidOperationException ex) { Warning = $"Couldn't list AMD game profiles: {ex.Message}"; return; }
        GameResults = all.Concat(_source.RequestedGames().Select(e => (Exe: e, Profile: "")))
            .Where(g => g.Exe.Contains(q, StringComparison.OrdinalIgnoreCase) || g.Profile.Contains(q, StringComparison.CurrentCultureIgnoreCase))
            .Select(g => g.Exe).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Take(MaxGameResults).ToList();
    }

    private void BuildGameRows()
    {
        if (!GamesAvailable || SelectedGame is not { } exe) { GameRows = []; return; }
        var profile = Profiles.ProfileFor(exe);
        var requests = _source.GameRequests(exe);
        var pending = _pending.Items.ContainsKey(AmdTweakSource.GameId(exe));
        var rows = new List<AmdGameRow>();
        foreach (var p in _properties)
        {
            var labels = _curated.FirstOrDefault(c => c.Feature == p.Feature)?.ValueLabels.GetValueOrDefault(p.Field);
            var options = p.Values.Keys.Order()
                .Select(v => new AmdValueOption(v, labels?.GetValueOrDefault(v) ?? v.ToString(System.Globalization.CultureInfo.CurrentCulture))).ToList();
            string? raw = null;
            try { raw = profile is null ? null : Profiles.ReadProperty(profile.Name, p.Property); }
            catch (InvalidOperationException ex) { Warning = $"Couldn't read {exe}'s profile: {ex.Message}"; }
            int? current = raw is null ? null : p.Values.Where(kv => kv.Value == raw).Select(kv => (int?)kv.Key).FirstOrDefault();
            var title = _curated.FirstOrDefault(c => c.Feature == p.Feature)?.Title ?? p.Feature.ToString();
            var row = new AmdGameRow
            {
                Feature = p.Feature, Field = p.Field,
                Title = AmdFeatures.Fields(p.Feature).Count > 1 ? $"{title}: {AmdFieldEditor.LabelFor(p.Field)}" : title,
                Options = options,
                CurrentText = raw is null ? "Driver default" : current is { } c ? options.First(o => o.Value == c).Label : $"{raw} (unrecognised)",
                IsEditable = CanEdit,
                IsPending = pending,
            };
            var requested = requests.TryGetValue((p.Feature, p.Field), out var r) ? r : current;
            row.Target = options.FirstOrDefault(o => o.Value == requested);
            rows.Add(row);
        }
        GameRows = rows;
    }

    /// <summary>The game's known per-game values, as field values.</summary>
    private List<(AmdFeature, string, int)> GameValues(string exe)
    {
        var profile = Profiles.ProfileFor(exe);
        if (profile is null) return [];
        var result = new List<(AmdFeature, string, int)>();
        foreach (var p in _properties)
            if (Profiles.ReadProperty(profile.Name, p.Property) is { } raw && p.Values.FirstOrDefault(kv => kv.Value == raw) is { Value: not null } hit)
                result.Add((p.Feature, p.Field, hit.Key));
        return result;
    }
}
