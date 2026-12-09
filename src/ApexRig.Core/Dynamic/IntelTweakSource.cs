using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ApexRig.Core.Catalog;
using ApexRig.Core.Intel;
using ApexRig.Core.Platform;

namespace ApexRig.Core.Dynamic;

/// <summary>
/// Turns the Intel driver settings the user asked to change on the Intel page into ordinary tweaks (preview, restore point,
/// journal, revert). Three kinds: a system-wide IGCL feature, a game's per-app values (one tweak per game), and a raw
/// value in the adapter's class key.
/// </summary>
public sealed class IntelTweakSource : IDynamicTweakSource
{
    public const string Category = "Intel driver settings";
    public const int MaxRequests = 500;
    public const string PinnedRevertNote = "Undo sets this game back to {0} rather than removing its entry.";
    public const string SwitchNote = "Turns on Intel's per-game settings.";
    private const int MaxRawName = 255;

    /// <summary>On-disk form of one request; <paramref name="Kind"/> is feature, game or raw.</summary>
    /// <param name="NewEntry">game: the game had no entry when first requested, so its tweak carries the entry step.</param>
    public sealed record PersistedRequest(string Kind, string? Feature, string? Exe, int? Value, bool? NewEntry,
        string? Name, string? RegKind, string? Data);

    private sealed class Game(bool newEntry)
    {
        public bool NewEntry { get; } = newEntry;
        public SortedDictionary<IntelFeature, int> Values { get; } = [];
    }

    private readonly IIntelSettings _settings;
    private readonly IIntelAdapter _adapter;
    private readonly Dictionary<IntelFeature, IntelCuratedSetting> _curated;
    private readonly Dictionary<string, IntelRawName> _rawNames;
    private readonly DynamicRequestFile? _store;
    private readonly Lock _gate = new();

    private readonly SortedDictionary<IntelFeature, int> _features = [];
    private readonly Dictionary<string, Game> _games = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Name, RegistryValue Value)> _raw = new(StringComparer.OrdinalIgnoreCase);

    public IntelTweakSource(IIntelSettings settings, IIntelAdapter adapter, IReadOnlyList<IntelCuratedSetting> curated,
        IReadOnlyList<IntelRawName> rawNames, DynamicRequestFile? store = null)
    {
        _settings = settings;
        _adapter = adapter;
        _curated = curated.ToDictionary(c => c.Feature);
        _rawNames = rawNames.GroupBy(n => n.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        _store = store;
        foreach (var e in store?.Load<PersistedRequest>() ?? [])
            if (Count < MaxRequests) TryRestore(e);   // untrusted file: re-validate and cap
    }

    public static string GlobalId(IntelFeature f) => $"intel.global.{f.ToString().ToLowerInvariant()}";
    public static string GameId(string exe) => $"intel.app-{Hash(IntelExe.Normalize(exe))}";
    public static string RawId(string name) => $"intel.raw.{Hash(name.ToLowerInvariant())}";

    /// <exception cref="ArgumentException">the feature isn't supported or the value isn't valid for it.</exception>
    /// <exception cref="InvalidOperationException">Intel settings aren't available, or too many requests.</exception>
    public void RequestFeature(IntelFeature f, int value)
    {
        Validate(f, value, perApp: false);
        lock (_gate) Add(_features.ContainsKey(f), () => _features[f] = value);
    }

    /// <exception cref="ArgumentException">bad program name, the feature can't be set per game, or the value isn't valid.</exception>
    /// <exception cref="InvalidOperationException">Intel settings aren't available, or too many requests.</exception>
    public void RequestGame(string exe, IntelFeature f, int value)
    {
        var key = IntelExe.Normalize(exe);   // before anything reaches the driver
        Validate(f, value, perApp: true);
        lock (_gate)
        {
            var exists = _games.TryGetValue(key, out var g) && g.Values.ContainsKey(f);
            Add(exists, () =>
            {
                if (g is null) _games[key] = g = new Game(!_settings.HasEntry(key));
                g.Values[f] = value;
            });
        }
    }

    /// <exception cref="ArgumentException">bad name, or not a DWORD/string/binary value.</exception>
    /// <exception cref="InvalidOperationException">no Intel adapter key, or too many requests.</exception>
    public void RequestRaw(string name, RegistryValue value)
    {
        ValidateRaw(name, value);
        if (_adapter.ClassKeyPath is null) throw new InvalidOperationException("The Intel driver's settings key wasn't found.");
        lock (_gate) Add(_raw.ContainsKey(name), () => _raw[name] = (name, value));
    }

    /// <summary>Drops the request behind a tweak id (after it was undone, or a pending change was discarded).</summary>
    public void Forget(string id)
    {
        lock (_gate)
        {
            var removed = _features.Keys.Where(f => GlobalId(f) == id).ToList().Count(_features.Remove)
                          + _games.Keys.Where(e => GameId(e) == id).ToList().Count(_games.Remove)
                          + _raw.Keys.Where(n => RawId(n) == id).ToList().Count(_raw.Remove);
            if (removed > 0) Persist();
        }
    }

    /// <summary>The games with requests (normalised file names).</summary>
    public IReadOnlyList<string> RequestedGames()
    {
        lock (_gate) return [.. _games.Keys];
    }

    /// <summary>The game's requested values, for the Games tab.</summary>
    public IReadOnlyDictionary<IntelFeature, int> GameRequests(string exe)
    {
        lock (_gate)
            return _games.TryGetValue(IntelExe.Normalize(exe), out var g) ? new Dictionary<IntelFeature, int>(g.Values) : [];
    }

    public IReadOnlyList<TweakDefinition> Generate()
    {
        List<(IntelFeature Feature, int Value)> features;
        List<(string Exe, bool NewEntry, List<(IntelFeature Feature, int Value)> Values)> games;
        List<(string Name, RegistryValue Value)> raw;
        lock (_gate)
        {
            features = _features.Select(kv => (kv.Key, kv.Value)).ToList();
            games = _games.Select(g => (g.Key, g.Value.NewEntry, g.Value.Values.Select(kv => (kv.Key, kv.Value)).ToList())).ToList();
            raw = [.. _raw.Values];
        }

        var result = new List<TweakDefinition>();
        if (_settings.IsAvailable)
        {
            var supported = _settings.Supported().ToDictionary(i => i.Feature);
            foreach (var (f, v) in features)
                if (supported.ContainsKey(f)) result.Add(BuildFeature(f, v, supported));
            foreach (var (exe, newEntry, values) in games)
                if (values.Where(e => supported.TryGetValue(e.Feature, out var i) && i.PerApp).ToList() is { Count: > 0 } ok)
                    result.Add(BuildGame(exe, newEntry, ok, supported));
        }
        if (_adapter.ClassKeyPath is { } path)
            foreach (var (name, value) in raw) result.Add(BuildRaw(path, name, value));
        return result;
    }

    private int Count => _features.Count + _games.Values.Sum(g => g.Values.Count) + _raw.Count;

    private void Add(bool replacing, Action store)
    {
        if (!replacing && Count >= MaxRequests)
            throw new InvalidOperationException($"ApexRig is already tracking too many Intel changes ({MaxRequests}). Apply or undo some first.");
        store();
        Persist();
    }

    private void Validate(IntelFeature f, int value, bool perApp)
    {
        if (!_settings.IsAvailable) throw new InvalidOperationException("Intel driver settings aren't available: " + _settings.UnavailableReason);
        var info = _settings.Supported().FirstOrDefault(i => i.Feature == f)
                   ?? throw new ArgumentException($"This Intel driver doesn't support {Title(f)}.", nameof(f));
        if (perApp && !info.PerApp) throw new ArgumentException($"{Title(f)} can't be set for a single game.", nameof(f));
        if (!IsValid(info, value)) throw new ArgumentException($"{value} isn't a valid value for {Title(f)}.", nameof(value));
    }

    private static bool IsValid(IntelFeatureInfo i, int v) => i.Choices switch
    {
        { } c when i.IsFlags => (v & ~c.Aggregate(0, (a, b) => a | b)) == 0,
        { } c => c.Contains(v),
        null => v >= i.Min && v <= i.Max,
    };

    private static void ValidateRaw(string name, RegistryValue value)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > MaxRawName || name.Any(char.IsControl))
            throw new ArgumentException("Not a valid setting name.", nameof(name));
        if (value.Kind is not (RegKind.DWord or RegKind.String or RegKind.Binary))
            throw new ArgumentException("Only number, text and binary settings can be changed.", nameof(value));
    }

    /// <summary>A value saved earlier must still be valid when the driver can say; an unavailable driver keeps it for later.</summary>
    private bool StillValid(IntelFeature f, int value, bool perApp) =>
        !_settings.IsAvailable || _settings.Supported().FirstOrDefault(i => i.Feature == f) is not { } info
        || ((!perApp || info.PerApp) && IsValid(info, value));

    private void TryRestore(PersistedRequest e)
    {
        try
        {
            switch (e.Kind)
            {
                case "feature" when Enum.TryParse<IntelFeature>(e.Feature, out var f) && Enum.IsDefined(f) && e.Value is { } v
                                    && StillValid(f, v, perApp: false):
                    _features[f] = v;
                    break;
                case "game" when Enum.TryParse<IntelFeature>(e.Feature, out var gf) && Enum.IsDefined(gf) && e.Value is { } gv
                                 && StillValid(gf, gv, perApp: true):
                    var exe = IntelExe.Normalize(e.Exe ?? "");
                    if (!_games.TryGetValue(exe, out var g)) _games[exe] = g = new Game(e.NewEntry ?? false);
                    g.Values[gf] = gv;
                    break;
                case "raw" when e.Name is not null && FromData(e.RegKind, e.Data) is { } rv:
                    ValidateRaw(e.Name, rv);
                    _raw[e.Name] = (e.Name, rv);
                    break;
            }
        }
        catch (ArgumentException) { }   // a bad entry is dropped, the rest load
    }

    private void Persist() => _store?.Save(
        _features.Select(f => new PersistedRequest("feature", f.Key.ToString(), null, f.Value, null, null, null, null))
        .Concat(_games.SelectMany(g => g.Value.Values.Select(kv =>
            new PersistedRequest("game", kv.Key.ToString(), g.Key, kv.Value, g.Value.NewEntry, null, null, null))))
        .Concat(_raw.Values.Select(r => new PersistedRequest("raw", null, null, null, null, r.Name, r.Value.Kind.ToString(), ToData(r.Value)))));

    private static string ToData(RegistryValue v) => v.Data switch
    {
        uint u => u.ToString(CultureInfo.InvariantCulture),
        byte[] b => Convert.ToBase64String(b),
        var o => o.ToString() ?? "",
    };

    private static RegistryValue? FromData(string? kind, string? data)
    {
        if (data is null || !Enum.TryParse<RegKind>(kind, out var k)) return null;
        try
        {
            return k switch
            {
                RegKind.DWord when uint.TryParse(data, NumberStyles.Integer, CultureInfo.InvariantCulture, out var u) => new RegistryValue(k, u),
                RegKind.String => new RegistryValue(k, data),
                RegKind.Binary => new RegistryValue(k, Convert.FromBase64String(data)),
                _ => null,
            };
        }
        catch (FormatException) { return null; }
    }

    private TweakDefinition BuildFeature(IntelFeature f, int value, IReadOnlyDictionary<IntelFeature, IntelFeatureInfo> supported)
    {
        var c = _curated.GetValueOrDefault(f);
        return Tweak(GlobalId(f), $"{Title(f)} → {Label(f, value)}", "System-wide", c?.Tier ?? Tier.Advanced,
            c?.Evidence ?? Evidence.Reported, RestartKind.None, c?.Description ?? "An Intel driver setting.",
            (c?.Implications ?? "") + " Applies to every game right away.", [new IntelFeatureAction(f, null, value)],
            warnings: UnreadableConflicts([f], supported));
    }

    /// <summary>
    /// Conflicting features the driver may switch off that ApexRig can't read (custom-struct features such as Endurance
    /// Gaming): undo restores the readable ones from its snapshot, but can't turn these back on, so the preview says so.
    /// </summary>
    private IReadOnlyList<LiveWarning> UnreadableConflicts(IEnumerable<IntelFeature> changed, IReadOnlyDictionary<IntelFeature, IntelFeatureInfo> supported)
    {
        var lost = changed.SelectMany(f => supported.TryGetValue(f, out var i) ? i.Conflicts : [])
            .Where(c => !supported.ContainsKey(c)).Distinct().Order().Select(Title).ToList();
        return lost.Count == 0 ? [] :
        [
            new LiveWarning(KnownConditions.IntelPresent, Severity.Medium,
                $"The driver may switch off {string.Join(" and ", lost)} when this is applied. ApexRig can't read "
                + (lost.Count == 1 ? "that setting" : "those settings") + ", so undo won't turn "
                + (lost.Count == 1 ? "it" : "them") + " back on; check them in Intel Graphics Software afterwards."),
        ];
    }

    private TweakDefinition BuildGame(string exe, bool newEntry, List<(IntelFeature Feature, int Value)> values,
        IReadOnlyDictionary<IntelFeature, IntelFeatureInfo> supported)
    {
        var actions = new List<TweakAction>();
        var notes = new List<string>();
        if (_settings.PerAppNeedsSwitch)
        {
            actions.Add(new IntelPerAppSwitchAction());
            notes.Add(SwitchNote);
        }
        // Recorded when the game was first requested, so the tweak's actions (and revert) don't change after the apply.
        if (newEntry) actions.Add(new IntelAppEntryAction(exe));
        actions.AddRange(values.Select(e => new IntelFeatureAction(e.Feature, exe, e.Value)));
        // IGCL can't tell whether a game has its own entry, so the note shows whenever removal isn't possible.
        if (!_settings.CanRemoveApp)
            notes.Add(string.Format(CultureInfo.InvariantCulture, PinnedRevertNote, string.Join(", ", values.Select(e => $"{Title(e.Feature)} {Current(e.Feature, exe)}"))));
        var description = string.Join(" ", new[] { "Per-game Intel graphics settings." }.Concat(notes));
        return Tweak(GameId(exe), $"{exe}: {string.Join(", ", values.Select(e => $"{Title(e.Feature)} → {Label(e.Feature, e.Value)}"))}",
            exe, Tier.Advanced, Evidence.Reported, RestartKind.None, description,
            "Takes effect the next time the game starts.", actions, warnings: UnreadableConflicts(values.Select(e => e.Feature), supported));
    }

    private TweakDefinition BuildRaw(string path, string name, RegistryValue value)
    {
        var known = _rawNames.GetValueOrDefault(name);
        var shown = value.Data is byte[] b ? Convert.ToHexString(b) : value.Data.ToString();
        return Tweak(RawId(name), $"{name} → {shown}", "Raw driver settings", Tier.Critical, Evidence.Reported, RestartKind.Reboot,
            known?.Title ?? "A raw Intel driver setting. ApexRig has no notes for it; change it only if you know what it does.",
            "Intel doesn't document these settings. A wrong value can make games misbehave or the driver fail to start.",
            [new RegistrySetAction(RegHive.Machine, path, name, value, null)],
            "Undo this change from History. If Windows won't show a picture, start in Safe Mode and undo it there.");
    }

    private string Current(IntelFeature f, string exe)
    {
        try { return Label(f, _settings.Read(f, exe)); }
        catch (InvalidOperationException) { return "its current value"; }
    }

    private string Title(IntelFeature f) => _curated.GetValueOrDefault(f)?.Title ?? f.ToString();

    private string Label(IntelFeature f, int value) =>
        _curated.GetValueOrDefault(f)?.ValueLabels.GetValueOrDefault(value) ?? value.ToString(CultureInfo.InvariantCulture);

    private static TweakDefinition Tweak(string id, string title, string sub, Tier tier, Evidence evidence, RestartKind restart,
        string description, string implications, IReadOnlyList<TweakAction> actions, string? recovery = null,
        IReadOnlyList<LiveWarning>? warnings = null) =>
        new(Id: id, Title: title, Category: Category, Subcategory: sub, Tags: ["intel"], Tier: tier, Evidence: evidence,
            Reversibility: Reversibility.Exact, Restart: restart, Description: description, Implications: implications.Trim(),
            Breaks: [], DependsOn: [], ConflictsWith: [], Affects: [],
            AppliesTo: new AppliesTo(AppliesTo.DefaultMinBuild, null, null, []), Recovery: recovery, Warnings: warnings ?? [], Actions: actions);

    private static string Hash(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..10];
}
