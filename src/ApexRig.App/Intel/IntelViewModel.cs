using System.Globalization;
using ApexRig.App.Nvidia;
using ApexRig.App.Presets;
using ApexRig.App.Services;
using ApexRig.Core.Amd;
using ApexRig.Core.Catalog;
using ApexRig.Core.Dynamic;
using ApexRig.Core.Engine;
using ApexRig.Core.Intel;
using ApexRig.Core.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ApexRig.App.Intel;

/// <summary>PnP ids of every display adapter present when ApexRig started (Win32_VideoController).</summary>
public sealed record IntelDisplayIds(IReadOnlyList<string> PnpIds);

/// <summary>
/// Intel page. Curated lists the IGCL 3D features the GPU supports; Explore lists the raw values in the adapter's class
/// key; Games (Task 8) sets per-game values. Each tab works on its own when another isn't available. Changes become
/// dynamic tweaks staged into Pending (Advanced mode only).
/// </summary>
public sealed partial class IntelViewModel : ObservableObject
{
    public const string Subtitle = "Tested on Intel integrated graphics only, not on an Arc card — please report anything that looks wrong.";

    private readonly CatalogState _state;
    private readonly IIntelSettings _intel;
    private readonly IIntelAdapter _adapter;
    private readonly IntelTweakSource _source;
    private readonly ChangeSet _pending;
    private readonly IReadOnlyList<IntelCuratedSetting> _curated;
    private readonly Dictionary<string, IntelRawName> _rawNames;
    private readonly bool _hasBackend;
    private readonly bool _discrete;
    private readonly bool _onlyIntel;
    private List<IntelRawRow> _allRaw = [];

    public IntelViewModel(CatalogState state, IIntelSettings intel, IIntelAdapter adapter, IntelTweakSource source, ChangeSet pending,
        SettingsStore settings, IReadOnlyList<IntelCuratedSetting> curated, IReadOnlyList<IntelRawName> rawNames,
        IntelArcDevices arc, IntelDisplayIds displays, IFileDialogs files)
    {
        _files = files;
        _state = state;
        _intel = intel;
        _adapter = adapter;
        _source = source;
        _pending = pending;
        _curated = curated;
        _rawNames = rawNames.GroupBy(n => n.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        CanEdit = settings.Current.AdvancedMode;

        CuratedAvailable = intel.IsAvailable;
        CuratedUnavailableReason = intel.IsAvailable ? null
            : "Intel driver settings aren't available: " + (intel.UnavailableReason ?? "Intel's control library (IGCL) wasn't found.");
        ExploreAvailable = adapter.ClassKeyPath is not null;
        ExploreUnavailableReason = ExploreAvailable ? null : "The Intel driver's settings key wasn't found in the registry.";
        AdapterName = intel.IsAvailable ? intel.AdapterName : adapter.DeviceName ?? "Intel graphics";
        GamesAvailable = intel.IsAvailable && intel.Supported().Any(i => i.PerApp);
        GamesUnavailableReason = GamesAvailable ? null
            : intel.IsAvailable ? "This Intel driver doesn't offer any per-game settings." : CuratedUnavailableReason;

        _hasBackend = CuratedAvailable || ExploreAvailable;
        _discrete = intel.IsAvailable && intel.IsDiscrete || displays.PnpIds.Any(arc.IsArc);
        _onlyIntel = IntelVisibility.OnlyIntel(displays.PnpIds);
        IsAvailable = Visible(settings.Current);

        settings.Changed += (_, s) =>
        {
            CanEdit = s.AdvancedMode;
            IsAvailable = Visible(s);
        };
        state.Refreshed += (_, _) => OnRefreshed();
        pending.Changed += (_, _) => UpdatePending();
        Reload();
    }

    /// <summary>Whether the sidebar shows the page; changes when the Settings switch is flipped.</summary>
    [ObservableProperty] public partial bool IsAvailable { get; private set; }

    public string AdapterName { get; }
    public bool CuratedAvailable { get; }
    public string? CuratedUnavailableReason { get; }
    public bool ExploreAvailable { get; }
    public string? ExploreUnavailableReason { get; }

    [ObservableProperty] public partial bool CanEdit { get; private set; }
    [ObservableProperty] public partial string? Warning { get; private set; }
    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial bool ChangedOnly { get; set; }
    [ObservableProperty] public partial IReadOnlyList<IntelFeatureRow> CuratedRows { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<IntelRawRow> ExploreRows { get; private set; } = [];

    partial void OnSearchChanged(string value) => ApplyFilter();
    partial void OnChangedOnlyChanged(bool value) => ApplyFilter();
    partial void OnCanEditChanged(bool value) => Reload();

    private bool Visible(Core.Storage.AppSettings s) => IntelVisibility.ShowPage(_hasBackend, _discrete, _onlyIntel, s.ShowIntelPage);

    [RelayCommand]
    private void StageFeature(IntelFeatureRow? row)
    {
        if (row is null) return;
        Warning = null;
        if (!CanEdit) { Warning = "Changing Intel settings needs Advanced mode."; return; }
        if (row.Problem() is { } problem) { Warning = problem; return; }
        var value = row.Target;
        Stage(IntelTweakSource.GlobalId(row.Feature), row.Title, () => _source.RequestFeature(row.Feature, value));
    }

    [RelayCommand]
    private void StageRaw(IntelRawRow? row)
    {
        if (row is null) return;
        Warning = null;
        if (!CanEdit) { Warning = "Changing Intel settings needs Advanced mode."; return; }
        if (!row.IsEditable) { Warning = $"{row.Name} isn't a value ApexRig can edit."; return; }
        RegistryValue value;
        switch (row.Value.Kind)
        {
            case RegKind.DWord:
                if (NvidiaSettingRow.Parse(row.TargetText) is not { } u) { Warning = "Enter a number, or hex like 0x3C."; return; }
                value = new RegistryValue(RegKind.DWord, u);
                break;
            case RegKind.String:
                value = new RegistryValue(RegKind.String, row.TargetText);
                break;
            default:
                try { value = new RegistryValue(RegKind.Binary, UmdText.Encode(row.TargetText.Trim(), UmdText.HasTerminator((byte[])row.Value.Data))); }
                catch (ArgumentException ex) { Warning = ex.Message; return; }
                break;
        }
        Stage(IntelTweakSource.RawId(row.Name), row.Name, () => _source.RequestRaw(row.Name, value));
    }

    private void Stage(string id, string what, Action request)
    {
        try { request(); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { Warning = ex.Message; return; }
        _state.Refresh();
        if (_state.Catalog.Find(id) is null || _state.Status.TryGetValue(id, out var s) && s.State == TweakState.Applied)
        {
            Warning = $"{what} already has that value, so nothing was staged.";
            // Keep the request: an applied ApexRig change's tweak must stay in the catalog so History can undo it.
            _pending.Remove(id);
            return;
        }
        _pending.Set(id, ChangeKind.Apply);
    }

    private void OnRefreshed()
    {
        var vanished = _pending.Items.Keys
            .Where(id => id.StartsWith("intel.", StringComparison.Ordinal) && _state.Catalog.Find(id) is null).ToList();
        foreach (var id in vanished) _pending.Remove(id);
        Reload();
    }

    private void Reload()
    {
        CuratedRows = CuratedAvailable ? BuildCurated() : [];
        _allRaw = ExploreAvailable ? BuildRaw() : [];
        ApplyFilter();
        ReloadGames();
    }

    private List<IntelFeatureRow> BuildCurated()
    {
        var supported = _intel.Supported().ToDictionary(i => i.Feature);
        var rows = new List<IntelFeatureRow>();
        foreach (var c in _curated)
        {
            if (!supported.TryGetValue(c.Feature, out var info)) continue;
            int current;
            try { current = _intel.Read(c.Feature, null); }
            catch (InvalidOperationException ex) { Warning = $"Couldn't read {c.Title}: {ex.Message}"; continue; }
            var id = IntelTweakSource.GlobalId(c.Feature);
            var row = Row(c, info, current, current, _state.Status.TryGetValue(id, out var st) && st.State == TweakState.Applied,
                _pending.Items.ContainsKey(id));
            if (c.Recommended is { } r) row.RecommendedText = "ApexRig suggests: " + row.Text(r);
            rows.Add(row);
        }
        return rows;
    }

    /// <summary>A feature's row for the Curated tab (system-wide) or the Games tab (one game).</summary>
    private IntelFeatureRow Row(IntelCuratedSetting c, IntelFeatureInfo info, int current, int value, bool setByApexRig, bool pending)
    {
        string Label(int v) => c.ValueLabels.GetValueOrDefault(v) ?? v.ToString(CultureInfo.CurrentCulture);
        var options = info.Choices is { } ch
            ? ch.Select(v => new IntelValueOption(v, Label(v))).ToList()
            : c.ValueLabels.Select(l => new IntelValueOption(l.Key, l.Value)).ToList();
        var flags = info.IsFlags && info.Choices is { } fl
            ? fl.Where(v => v != 0).Select(v => new IntelFlagOption { Value = v, Label = Label(v), IsChecked = (value & v) != 0 }).ToList()
            : [];
        return new IntelFeatureRow
        {
            Feature = c.Feature, Title = c.Title, Description = c.Description, Implications = c.Implications,
            TierText = c.Tier.ToString(), EvidenceText = c.Evidence.ToString(), Info = info, Options = options, Flags = flags,
            Current = current, Value = value, IsEditable = CanEdit, SetByApexRig = setByApexRig, IsPending = pending,
        };
    }

    private List<IntelRawRow> BuildRaw()
    {
        var rows = new List<IntelRawRow>();
        foreach (var (name, value) in _adapter.Values())
        {
            var known = _rawNames.GetValueOrDefault(name);
            var current = IntelRawRow.Text(value);
            var editable = value.Kind is RegKind.DWord or RegKind.String
                           || value.Kind == RegKind.Binary && UmdText.Decode((byte[])value.Data) is not null;
            var id = IntelTweakSource.RawId(name);
            rows.Add(new IntelRawRow
            {
                Name = name, Title = known?.Title ?? "", Value = value, CurrentText = current,
                DefaultText = known?.Default is { } d ? IntelRawRow.Text(d) : "—",
                IsChanged = known?.Default is { } def && IntelRawRow.Text(def) != current,
                IsEditable = CanEdit && editable,
                SetByApexRig = _state.Status.TryGetValue(id, out var st) && st.State == TweakState.Applied,
                TargetText = editable ? current : "",
                IsPending = _pending.Items.ContainsKey(id),
            });
        }
        return [.. rows.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)];
    }

    private void ApplyFilter()
    {
        IEnumerable<IntelRawRow> rows = _allRaw;
        if (ChangedOnly) rows = rows.Where(r => r.IsChanged);
        if (!string.IsNullOrWhiteSpace(Search))
        {
            var q = Search.Trim();
            rows = rows.Where(r => r.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || r.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase));
        }
        ExploreRows = rows.ToList();
    }

    private void UpdatePending()
    {
        foreach (var r in CuratedRows) r.IsPending = _pending.Items.ContainsKey(IntelTweakSource.GlobalId(r.Feature));
        foreach (var r in _allRaw) r.IsPending = _pending.Items.ContainsKey(IntelTweakSource.RawId(r.Name));
        UpdateGamesPending();
    }
}
