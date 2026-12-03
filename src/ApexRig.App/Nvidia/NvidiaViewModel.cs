using ApexRig.App.Presets;
using ApexRig.App.Services;
using ApexRig.Core.Dynamic;
using ApexRig.Core.Engine;
using ApexRig.Core.Nvidia;
using ApexRig.Core.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ApexRig.App.Nvidia;

/// <summary>
/// NVIDIA page. Explore (default) lists every setting on the selected profile; Curated explains common ones on the
/// global profile; Games picks a profile. Changes become dynamic tweaks staged into Pending (Advanced mode only).
/// </summary>
public sealed partial class NvidiaViewModel : ObservableObject
{
    private readonly CatalogState _state;
    private readonly INvidiaDrs _drs;
    private readonly NvidiaTweakSource _source;
    private readonly ChangeSet _pending;
    private readonly Dictionary<uint, NvidiaCuratedSetting> _curated;
    private readonly IReadOnlyList<NvidiaCuratedSetting> _curatedList;
    private readonly Dictionary<uint, NvidiaSettingName> _names;
    private readonly IFileDialogs _dialogs;
    private Dictionary<uint, string> _driverNames = [];
    private Dictionary<uint, NvidiaSettingType> _availableTypes = [];
    private List<NvidiaSettingRow> _allRows = [];

    public NvidiaViewModel(CatalogState state, INvidiaDrs drs, NvidiaTweakSource source, ChangeSet pending, SettingsStore settings,
        IReadOnlyList<NvidiaCuratedSetting> curated, IReadOnlyList<NvidiaSettingName> names, IFileDialogs dialogs)
    {
        _state = state;
        _drs = drs;
        _source = source;
        _pending = pending;
        _curatedList = curated;
        _curated = curated.ToDictionary(c => c.Id);
        _names = names.ToDictionary(n => n.Id);
        _dialogs = dialogs;
        CanEdit = settings.Current.AdvancedMode;
        IsAvailable = drs.IsAvailable;
        UnavailableReason = drs.UnavailableReason;

        if (IsAvailable)
        {
            try
            {
                GlobalProfile = drs.GlobalProfileName();
                var available = drs.AvailableSettings().GroupBy(s => s.Id).Select(g => g.First()).ToList();
                _driverNames = available.ToDictionary(s => s.Id, s => s.Name);
                _availableTypes = available.ToDictionary(s => s.Id, s => s.Type);
            }
            catch (InvalidOperationException ex) { IsAvailable = false; UnavailableReason = ex.Message; }
        }
        SelectedProfile = GlobalProfile;

        settings.Changed += (_, s) => CanEdit = s.AdvancedMode;
        state.Refreshed += (_, _) => OnRefreshed();
        pending.Changed += (_, _) => UpdatePending();
        Reload();
    }

    public bool IsAvailable { get; }
    public string? UnavailableReason { get; }
    public string GlobalProfile { get; } = "";

    [ObservableProperty] public partial string SelectedProfile { get; set; } = "";
    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial bool ChangedOnly { get; set; }
    [ObservableProperty] public partial bool CanEdit { get; private set; }
    [ObservableProperty] public partial string? Warning { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<NvidiaSettingRow> ExploreRows { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<NvidiaSettingRow> CuratedRows { get; private set; } = [];

    // ---- Games ----
    public const int MaxGameResults = 200;
    private IReadOnlyList<NvidiaProfile>? _profiles;

    [ObservableProperty] public partial string GameSearch { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<NvidiaProfile> GameResults { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<string> ChangedGames { get; private set; } = [];
    [ObservableProperty] public partial bool ChangedGamesLoading { get; private set; }

    partial void OnGameSearchChanged(string value)
    {
        if (!IsAvailable || string.IsNullOrWhiteSpace(value)) { GameResults = []; return; }
        try { _profiles ??= _drs.Profiles(); }
        catch (InvalidOperationException ex) { Warning = $"Couldn't list NVIDIA profiles: {ex.Message}"; return; }
        var q = value.Trim();
        GameResults = _profiles.Where(p => p.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase))
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).Take(MaxGameResults).ToList();
    }

    /// <summary>Finds profiles with at least one setting that differs from the driver default (background; 8000+ profiles).</summary>
    [RelayCommand]
    private async Task LoadChangedGames()
    {
        if (!IsAvailable || ChangedGamesLoading) return;
        ChangedGamesLoading = true;
        try
        {
            ChangedGames = await Task.Run(() => (IReadOnlyList<string>)_drs.Profiles()
                .Where(p => p.SettingCount > 0)
                .Where(p => _drs.Settings(p.Name).Any(s => s.IsSet && (s.DefaultValue is null || s.Value != s.DefaultValue)))
                .Select(p => p.Name).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList());
        }
        catch (InvalidOperationException ex) { Warning = $"Couldn't scan NVIDIA profiles: {ex.Message}"; }
        finally { ChangedGamesLoading = false; }
    }

    [RelayCommand]
    private void OpenGame(string? profile)
    {
        if (!string.IsNullOrEmpty(profile)) SelectedProfile = profile;
    }

    // ---- Export / import ----
    [RelayCommand]
    private async Task Export()
    {
        Warning = null;
        if (!IsAvailable) return;
        try
        {
            var changed = _drs.Settings(SelectedProfile).Where(s => s.IsSet && (s.DefaultValue is null || s.Value != s.DefaultValue));
            await _dialogs.SaveJson($"{SelectedProfile}.apexrig-nvidia.json", NvidiaProfileExport.Export(SelectedProfile, changed));
        }
        catch (InvalidOperationException ex) { Warning = $"Couldn't read the profile: {ex.Message}"; }
    }

    /// <summary>Stages an exported profile's settings into Pending. Nothing is written to the driver directly.</summary>
    [RelayCommand]
    private async Task Import()
    {
        Warning = null;
        if (!CanEdit) { Warning = "Importing NVIDIA settings needs Advanced mode."; return; }
        var path = await _dialogs.OpenJson();
        if (path is null) return;
        string json;
        try
        {
            if (new FileInfo(path).Length > NvidiaProfileExport.MaxBytes) { Warning = "The file is larger than 1 MB, which is far too big for a profile."; return; }
            json = await File.ReadAllTextAsync(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Warning = $"Couldn't read the file: {ex.Message}"; return; }

        // Only settings known to be numbers: the driver says DWORD, or ApexRig has value labels for a hidden setting.
        var known = new HashSet<uint>(_availableTypes.Where(kv => kv.Value == NvidiaSettingType.Dword).Select(kv => kv.Key)
            .Concat(_curated.Values.Where(c => c.Values.Count > 0 && !_availableTypes.ContainsKey(c.Id)).Select(c => c.Id))
            .Concat(_names.Values.Where(n => n.Values.Count > 0 && !_availableTypes.ContainsKey(n.Id)).Select(n => n.Id)));
        var result = NvidiaProfileExport.Import(json, known.Contains);
        if (result.Error is not null) { Warning = result.Error; return; }
        var profile = result.Profile!;
        bool exists;
        try { exists = _drs.Read(profile, 0) is not null; }
        catch (InvalidOperationException ex) { Warning = $"Couldn't read NVIDIA profiles: {ex.Message}"; return; }
        if (!exists) { Warning = $"There's no NVIDIA profile named '{profile}' on this PC."; return; }

        var requested = new List<uint>();
        var refused = 0;
        foreach (var (id, value) in result.Settings)
        {
            try { _source.Request(profile, id, value); requested.Add(id); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { refused++; }
        }
        _state.Refresh();
        var staged = 0;
        foreach (var id in requested)
        {
            var tweakId = NvidiaTweakSource.IdFor(profile, id);
            if (_state.Catalog.Find(tweakId) is null || _state.Status.TryGetValue(tweakId, out var st) && st.State == TweakState.Applied) continue;
            _pending.Set(tweakId, ChangeKind.Apply);
            staged++;
        }
        var skipped = result.Skipped + refused;
        Warning = $"Staged {staged} setting{(staged == 1 ? "" : "s")} for {profile} in Pending."
                  + (skipped > 0 ? $" {skipped} unknown or unsupported setting{(skipped == 1 ? " was" : "s were")} left out." : "");
    }

    partial void OnSelectedProfileChanged(string value) => Reload();
    partial void OnSearchChanged(string value) => ApplyFilter();
    partial void OnChangedOnlyChanged(bool value) => ApplyFilter();
    partial void OnCanEditChanged(bool value) => Reload();

    [RelayCommand]
    private void StageValue(NvidiaSettingRow? row)
    {
        if (row is null || !row.IsEditable) return;
        Warning = null;
        if (row.TargetValue is not { } value) { Warning = "Enter a value: a number, or hex like 0x3C."; return; }
        StageWith(row, () => _source.Request(ProfileOf(row), row.Id, value));
    }

    [RelayCommand]
    private void StageReset(NvidiaSettingRow? row)
    {
        if (row is null || !row.IsEditable) return;
        Warning = null;
        StageWith(row, () => _source.RequestUnset(ProfileOf(row), row.Id));
    }

    private string ProfileOf(NvidiaSettingRow row) => CuratedRows.Contains(row) ? GlobalProfile : SelectedProfile;

    private void StageWith(NvidiaSettingRow row, Action request)
    {
        var profile = ProfileOf(row);
        try { request(); }
        catch (ArgumentException ex) { Warning = ex.Message; return; }
        catch (InvalidOperationException ex) { Warning = ex.Message; return; }
        _state.Refresh();

        var id = NvidiaTweakSource.IdFor(profile, row.Id);
        if (_state.Catalog.Find(id) is null || _state.Status.TryGetValue(id, out var s) && s.State == TweakState.Applied)
        {
            Warning = $"{row.Name} already has that value on {profile}, so nothing was staged.";
            _pending.Remove(id);
            return;
        }
        _pending.Set(id, ChangeKind.Apply);
    }

    private void OnRefreshed()
    {
        var vanished = _pending.Items.Keys
            .Where(id => id.StartsWith("nvidia.", StringComparison.Ordinal) && _state.Catalog.Find(id) is null).ToList();
        foreach (var id in vanished) _pending.Remove(id);
        Reload();
    }

    private void Reload()
    {
        if (!IsAvailable || string.IsNullOrEmpty(SelectedProfile)) { _allRows = []; ExploreRows = []; CuratedRows = []; return; }
        try
        {
            var set = _drs.Settings(SelectedProfile).ToDictionary(s => s.Id);
            var ids = _driverNames.Keys.Concat(set.Keys).Distinct();
            _allRows = ids.Select(id => BuildRow(SelectedProfile, id, set.GetValueOrDefault(id)))
                .OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

            var global = SelectedProfile == GlobalProfile ? set : _drs.Settings(GlobalProfile).ToDictionary(s => s.Id);
            CuratedRows = _curatedList.Select(c => BuildRow(GlobalProfile, c.Id, global.GetValueOrDefault(c.Id))).ToList();
        }
        catch (InvalidOperationException ex)
        {
            Warning = $"Couldn't read NVIDIA settings: {ex.Message}";
            _allRows = [];
            CuratedRows = [];
        }
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        IEnumerable<NvidiaSettingRow> rows = _allRows;
        if (ChangedOnly) rows = rows.Where(r => r.IsChanged);
        if (!string.IsNullOrWhiteSpace(Search))
        {
            var q = Search.Trim();
            rows = rows.Where(r => r.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                                   || r.IdHex.Contains(q, StringComparison.OrdinalIgnoreCase));
        }
        ExploreRows = rows.ToList();
    }

    private void UpdatePending()
    {
        foreach (var r in _allRows) r.IsPending = _pending.Items.ContainsKey(NvidiaTweakSource.IdFor(SelectedProfile, r.Id));
        foreach (var r in CuratedRows) r.IsPending = _pending.Items.ContainsKey(NvidiaTweakSource.IdFor(GlobalProfile, r.Id));
    }

    private NvidiaSettingRow BuildRow(string profile, uint id, NvidiaSetting? setting)
    {
        var curated = _curated.GetValueOrDefault(id);
        var tableName = _names.GetValueOrDefault(id);
        var driverName = setting?.DriverName ?? _driverNames.GetValueOrDefault(id);
        var (name, source) = curated is not null ? (curated.Title, "curated")
            : driverName is not null ? (driverName, "driver")
            : tableName is not null ? (tableName.Name, "table")
            : ($"Unknown setting 0x{id:X8}", "unknown");
        var labels = curated?.Values is { Count: > 0 } cv ? cv : tableName?.Values ?? [];
        var options = labels.Select(l => new ValueOption(l.Value, l.Label)).ToList();
        string Text(uint v) => options.FirstOrDefault(o => o.Value == v)?.Label ?? $"0x{v:X8}";

        // Rows exist only for the driver's public settings and settings the profile has, so the type is always known.
        var type = setting?.Type ?? _availableTypes.GetValueOrDefault(id, NvidiaSettingType.Binary);
        var current = setting is null ? "Not set (driver default)"
            : type != NvidiaSettingType.Dword ? "(text value)"
            : Text(setting.Value ?? 0);
        var tweakId = NvidiaTweakSource.IdFor(profile, id);
        var row = new NvidiaSettingRow
        {
            Id = id, Name = name, NameSource = source, Type = type, CurrentText = current,
            DefaultText = setting?.DefaultValue is { } d ? Text(d) : "—",
            IsSet = setting?.IsSet == true,
            IsChanged = setting is { IsSet: true } && (setting.DefaultValue is null || setting.Value != setting.DefaultValue),
            SetByApexRig = _state.Status.TryGetValue(tweakId, out var st) && st.State == TweakState.Applied,
            Options = options,
            IsEditable = CanEdit && type == NvidiaSettingType.Dword,
            Summary = NvidiaSettingHelp.Summary(id, curated?.Description),
            Description = curated?.Description, Implications = curated?.Implications,
            RecommendedText = curated?.Recommended is { } r ? $"ApexRig suggests: {Text(r)}" : null,
            TierText = curated?.Tier.ToString(),
            IsPending = _pending.Items.ContainsKey(tweakId),
        };
        if (setting?.Value is { } v) row.TargetValue = v;
        return row;
    }
}
