using ApexRig.App.Apply;
using ApexRig.App.Nvidia;
using ApexRig.App.Presets;
using ApexRig.App.Services;
using ApexRig.Core.Amd;
using ApexRig.Core.Catalog;
using ApexRig.Core.Dynamic;
using ApexRig.Core.Engine;
using ApexRig.Core.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ApexRig.App.Amd;

/// <summary>
/// AMD page. Curated lists the ADLX system-wide features; Explore lists the raw driver values under the adapter's UMD
/// key; Games (Task 8) edits per-game profiles. Each tab works on its own when another isn't available. Changes become
/// dynamic tweaks staged into Pending (Advanced mode only).
/// </summary>
public sealed partial class AmdViewModel : ObservableObject
{
    public const string Subtitle = "Built without testing on an AMD card — please report anything that looks wrong.";
    private const string DefSuffix = "_DEF";

    private readonly CatalogState _state;
    private readonly IAmdSettings _amd;
    private readonly IAmdAdapter _adapter;
    private readonly AmdTweakSource _source;
    private readonly ChangeSet _pending;
    private readonly IDialogService _dialogs;
    private readonly IReadOnlyList<AmdCuratedSetting> _curated;
    private readonly Dictionary<string, AmdUmdName> _umdNames;
    private List<AmdRawRow> _allRaw = [];

    public AmdViewModel(CatalogState state, IAmdSettings amd, IAmdProfiles profiles, IAmdAdapter adapter,
        ApexRig.Core.AmdDriver.IAmdCardInfo cards, AmdTweakSource source,
        ChangeSet pending, SettingsStore settings, IReadOnlyList<AmdCuratedSetting> curated, IReadOnlyList<AmdProfileProperty> properties,
        IReadOnlyList<AmdUmdName> umdNames, IDialogService dialogs, IFileDialogs files)
    {
        _properties = properties;
        _files = files;
        _state = state;
        _amd = amd;
        Profiles = profiles;
        _adapter = adapter;
        _source = source;
        _pending = pending;
        _dialogs = dialogs;
        _curated = curated;
        _umdNames = umdNames.GroupBy(n => n.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        CanEdit = settings.Current.AdvancedMode;

        var card = ApexRig.Core.AmdDriver.AmdCards.Choose(cards.All(), amd.IsAvailable ? amd.GpuName : null);
        IsAvailable = Available(adapter, amd, profiles, card is not null);
        GpuName = amd.IsAvailable ? amd.GpuName : adapter.DeviceName ?? card?.Name ?? "AMD graphics";
        CuratedAvailable = amd.IsAvailable;
        CuratedUnavailableReason = amd.IsAvailable ? null : amd.UnavailableReason ?? "AMD's settings library (ADLX) isn't available.";
        GamesAvailable = profiles.IsAvailable;
        GamesUnavailableReason = profiles.IsAvailable ? null : profiles.UnavailableReason ?? "AMD game profiles aren't available.";
        ExploreAvailable = adapter.UmdKeyPath is not null;
        ExploreUnavailableReason = ExploreAvailable ? null : "The AMD driver's settings key wasn't found in the registry.";

        settings.Changed += (_, s) => CanEdit = s.AdvancedMode;
        state.Refreshed += (_, _) => OnRefreshed();
        pending.Changed += (_, _) => UpdatePending();
        Reload();
    }

    /// <summary>The page appears for any AMD display device, even without a working AMD driver (the Driver tab helps
    /// there; phase 9b), or when the AMD driver key is present and at least one tab can work (phase 9a §6.6.5).</summary>
    public static bool Available(IAmdAdapter adapter, IAmdSettings settings, IAmdProfiles profiles, bool amdCardPresent) =>
        amdCardPresent || adapter.IsPresent && (settings.IsAvailable || profiles.IsAvailable || adapter.UmdKeyPath is not null);

    internal IAmdProfiles Profiles { get; }
    public bool IsAvailable { get; }
    public string GpuName { get; }
    public bool CuratedAvailable { get; }
    public string? CuratedUnavailableReason { get; }
    public bool GamesAvailable { get; }
    public string? GamesUnavailableReason { get; }
    public bool ExploreAvailable { get; }
    public string? ExploreUnavailableReason { get; }

    [ObservableProperty] public partial bool CanEdit { get; private set; }
    [ObservableProperty] public partial string? Warning { get; private set; }
    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial bool ChangedOnly { get; set; }
    [ObservableProperty] public partial IReadOnlyList<AmdFeatureRow> CuratedRows { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<AmdRawRow> ExploreRows { get; private set; } = [];

    partial void OnSearchChanged(string value) => ApplyFilter();
    partial void OnChangedOnlyChanged(bool value) => ApplyFilter();
    partial void OnCanEditChanged(bool value) => Reload();

    [RelayCommand]
    private void StageFeature(AmdFeatureRow? row)
    {
        if (row is null) return;
        Warning = null;
        if (!CanEdit) { Warning = "Changing AMD settings needs Advanced mode."; return; }
        if (row.Fields.Select(f => f.Problem()).FirstOrDefault(p => p is not null) is { } problem) { Warning = problem; return; }
        var target = new AmdFeatureState(row.Feature, row.Fields.ToDictionary(f => f.Field, f => f.Value));
        Stage(AmdTweakSource.GlobalId(row.Feature), row.Title, () => _source.RequestFeature(target));
    }

    [RelayCommand]
    private void StageRaw(AmdRawRow? row)
    {
        if (row is null) return;
        Warning = null;
        if (!CanEdit) { Warning = "Changing AMD settings needs Advanced mode."; return; }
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
        Stage(AmdTweakSource.UmdId(row.Name), row.Name, () => _source.RequestUmd(row.Name, value));
    }

    /// <summary>Clears the driver's shader cache right away (not a tweak: there's nothing to undo).</summary>
    [RelayCommand]
    private async Task ResetShaderCache()
    {
        Warning = null;
        if (!CuratedAvailable) return;
        if (!await _dialogs.Ask("Reset the AMD shader cache?",
                "Games rebuild their shaders the next time they start, so the first minutes may stutter. This can't be undone, "
                + "but nothing is lost: the cache refills on its own.", "Reset")) return;
        try
        {
            _amd.ResetShaderCache();
            Warning = "The shader cache was reset.";
        }
        catch (InvalidOperationException ex) { Warning = $"Couldn't reset the shader cache: {ex.Message}"; }
    }

    private void Stage(string id, string what, Action request)
    {
        try { request(); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { Warning = ex.Message; return; }
        _state.Refresh();
        if (_state.Catalog.Find(id) is null || _state.Status.TryGetValue(id, out var s) && s.State == TweakState.Applied)
        {
            Warning = $"{what} already has those values, so nothing was staged.";
            // Keep the request: when an applied ApexRig change produced this state, its tweak must stay in the catalog so
            // History can still undo it (forgetting it here once made that change impossible to undo).
            _pending.Remove(id);
            return;
        }
        _pending.Set(id, ChangeKind.Apply);
    }

    private void OnRefreshed()
    {
        var vanished = _pending.Items.Keys
            .Where(id => id.StartsWith("amd.", StringComparison.Ordinal) && _state.Catalog.Find(id) is null).ToList();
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

    private List<AmdFeatureRow> BuildCurated()
    {
        var rows = new List<AmdFeatureRow>();
        foreach (var c in _curated)
        {
            if (!_amd.IsSupported(c.Feature)) continue;
            AmdFeatureState current;
            IReadOnlyList<AmdFieldRange> ranges;
            try { current = _amd.Read(c.Feature); ranges = _amd.Ranges(c.Feature); }
            catch (InvalidOperationException ex) { Warning = $"Couldn't read {c.Title}: {ex.Message}"; continue; }
            var fields = AmdFeatures.Fields(c.Feature).Select(field =>
            {
                var range = ranges.FirstOrDefault(r => r.Field == field) ?? new AmdFieldRange(field, int.MinValue, int.MaxValue, 1, null);
                var labels = c.ValueLabels.GetValueOrDefault(field);
                var options = range.Choices is { } ch
                    ? ch.Select(v => new AmdValueOption(v, labels?.GetValueOrDefault(v) ?? v.ToString(System.Globalization.CultureInfo.CurrentCulture))).ToList()
                    : labels?.Select(l => new AmdValueOption(l.Key, l.Value)).ToList() ?? [];
                var value = current.Values.GetValueOrDefault(field);
                return new AmdFieldEditor { Field = field, Label = AmdFieldEditor.LabelFor(field), Range = range, Options = options, Current = value, Value = value };
            }).ToList();
            var id = AmdTweakSource.GlobalId(c.Feature);
            rows.Add(new AmdFeatureRow
            {
                Feature = c.Feature, Title = c.Title, Description = c.Description, Implications = c.Implications,
                TierText = c.Tier.ToString(), EvidenceText = c.Evidence.ToString(),
                RecommendedText = c.Recommended is { Count: > 0 } r
                    ? "ApexRig suggests: " + string.Join(", ", r.Select(kv => $"{AmdFieldEditor.LabelFor(kv.Key)} {fields.First(f => f.Field == kv.Key).Text(kv.Value)}"))
                    : null,
                Fields = fields, IsEditable = CanEdit,
                SetByApexRig = _state.Status.TryGetValue(id, out var st) && st.State == TweakState.Applied,
                IsPending = _pending.Items.ContainsKey(id),
            });
        }
        return rows;
    }

    private List<AmdRawRow> BuildRaw()
    {
        var values = _adapter.UmdValues().ToDictionary(v => v.Name, v => v.Value, StringComparer.OrdinalIgnoreCase);
        var rows = new List<AmdRawRow>();
        foreach (var (name, value) in values)
        {
            // <name>_DEF holds the driver default for <name>: it feeds the Default column instead of being a row.
            if (name.EndsWith(DefSuffix, StringComparison.OrdinalIgnoreCase) && values.ContainsKey(name[..^DefSuffix.Length])) continue;
            var known = _umdNames.GetValueOrDefault(name);
            var def = known?.Default ?? values.GetValueOrDefault(name + DefSuffix);
            var current = AmdRawRow.Text(value);
            var editable = value.Kind is RegKind.DWord or RegKind.String
                           || value.Kind == RegKind.Binary && UmdText.Decode((byte[])value.Data) is not null;
            var id = AmdTweakSource.UmdId(name);
            rows.Add(new AmdRawRow
            {
                Name = name, Title = known?.Title ?? "", Value = value, CurrentText = current,
                DefaultText = def is null ? "—" : AmdRawRow.Text(def),
                IsChanged = def is not null && AmdRawRow.Text(def) != current,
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
        IEnumerable<AmdRawRow> rows = _allRaw;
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
        foreach (var r in CuratedRows) r.IsPending = _pending.Items.ContainsKey(AmdTweakSource.GlobalId(r.Feature));
        foreach (var r in _allRaw) r.IsPending = _pending.Items.ContainsKey(AmdTweakSource.UmdId(r.Name));
        UpdateGamesPending();
    }
}
