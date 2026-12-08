using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ApexRig.Core.Amd;
using ApexRig.Core.Catalog;
using ApexRig.Core.Platform;

namespace ApexRig.Core.Dynamic;

/// <summary>
/// Turns the AMD driver settings the user asked to change on the AMD page into ordinary tweaks (preview, restore point,
/// journal, revert). Three kinds: a system-wide ADLX feature, a game's profile properties (one tweak per game, so the
/// profile ApexRig created is removed when the game's changes are undone), and a raw UMD registry value.
/// </summary>
public sealed class AmdTweakSource : IDynamicTweakSource
{
    public const string Category = "AMD driver settings";
    public const int MaxRequests = 500;
    public const string ProfilePrefix = "ApexRig: ";
    private const int MaxUmdName = 255;

    /// <summary>On-disk form of one request; <paramref name="Kind"/> is feature, game or umd. Game Value null = reset.</summary>
    public sealed record PersistedRequest(string Kind, string? Feature, Dictionary<string, int>? Values, string? Exe, string? Field,
        int? Value, string? Name, string? RegKind, string? Data);

    private readonly IAmdSettings _settings;
    private readonly IAmdProfiles _profiles;
    private readonly IAmdAdapter _adapter;
    private readonly Dictionary<AmdFeature, AmdCuratedSetting> _curated;
    private readonly Dictionary<(AmdFeature, string), AmdProfileProperty> _properties;
    private readonly Dictionary<string, AmdUmdName> _umdNames;
    private readonly DynamicRequestFile? _store;
    private readonly Lock _gate = new();

    private readonly Dictionary<AmdFeature, AmdFeatureState> _features = [];
    private readonly Dictionary<string, SortedDictionary<(AmdFeature Feature, string Field), int?>> _games = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Name, RegistryValue Value)> _umd = new(StringComparer.OrdinalIgnoreCase);

    public AmdTweakSource(IAmdSettings settings, IAmdProfiles profiles, IAmdAdapter adapter,
        IReadOnlyList<AmdCuratedSetting> curated, IReadOnlyList<AmdProfileProperty> properties,
        IReadOnlyList<AmdUmdName> umdNames, DynamicRequestFile? store = null)
    {
        _settings = settings;
        _profiles = profiles;
        _adapter = adapter;
        _curated = curated.ToDictionary(c => c.Feature);
        _properties = properties.ToDictionary(p => (p.Feature, p.Field));
        _umdNames = umdNames.GroupBy(n => n.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        _store = store;
        foreach (var e in store?.Load<PersistedRequest>() ?? [])
            if (Count < MaxRequests) TryRestore(e);   // untrusted file: re-validate and cap
    }

    public static string GlobalId(AmdFeature f) => $"amd.global.{f.ToString().ToLowerInvariant()}";
    public static string GameId(string exe) => $"amd.profile-{Hash(AmdExe.Normalize(exe))}";
    public static string UmdId(string name) => $"amd.umd.{Hash(name.ToLowerInvariant())}";
    public static string ProfileNameFor(string exe) => ProfilePrefix + AmdExe.Normalize(exe);

    /// <exception cref="ArgumentException">the state's fields aren't exactly the feature's fields.</exception>
    public void RequestFeature(AmdFeatureState target)
    {
        ValidateFeature(target);
        lock (_gate) Add(_features.ContainsKey(target.Feature), () => _features[target.Feature] = target);
    }

    /// <exception cref="ArgumentException">no known per-game property for this field, or the value has no mapping.</exception>
    /// <exception cref="InvalidOperationException">AMD game profiles aren't available, or too many requests.</exception>
    public void RequestGame(string exe, AmdFeature feature, string field, int value)
    {
        var property = GameProperty(feature, field);
        if (!property.Values.ContainsKey(value)) throw new ArgumentException($"{value} isn't a value ApexRig knows for this game setting.", nameof(value));
        StoreGame(exe, feature, field, value);
    }

    /// <summary>Requests removing the game's own value, so the driver default applies.</summary>
    public void RequestGameReset(string exe, AmdFeature feature, string field)
    {
        GameProperty(feature, field);
        StoreGame(exe, feature, field, null);
    }

    /// <exception cref="ArgumentException">bad name, or not a DWORD/string/binary value.</exception>
    /// <exception cref="InvalidOperationException">no AMD adapter key, or too many requests.</exception>
    public void RequestUmd(string name, RegistryValue value)
    {
        ValidateUmd(name, value);
        if (_adapter.UmdKeyPath is null) throw new InvalidOperationException("The AMD driver's settings key wasn't found.");
        lock (_gate) Add(_umd.ContainsKey(name), () => _umd[name] = (name, value));
    }

    /// <summary>Drops the request behind a tweak id (after it was undone, or a pending change was discarded).</summary>
    public void Forget(string id)
    {
        lock (_gate)
        {
            var removed = _features.Keys.Where(f => GlobalId(f) == id).ToList().Count(_features.Remove)
                          + _games.Keys.Where(e => GameId(e) == id).ToList().Count(_games.Remove)
                          + _umd.Keys.Where(n => UmdId(n) == id).ToList().Count(_umd.Remove);
            if (removed > 0) Persist();
        }
    }

    /// <summary>The games with requests (normalised file names).</summary>
    public IReadOnlyList<string> RequestedGames()
    {
        lock (_gate) return [.. _games.Keys];
    }

    /// <summary>The game's requested field values (null = reset), for the Games tab.</summary>
    public IReadOnlyDictionary<(AmdFeature Feature, string Field), int?> GameRequests(string exe)
    {
        lock (_gate)
            return _games.TryGetValue(AmdExe.Normalize(exe), out var g) ? new Dictionary<(AmdFeature, string), int?>(g) : [];
    }

    public IReadOnlyList<TweakDefinition> Generate()
    {
        List<AmdFeatureState> features;
        List<(string Exe, List<((AmdFeature Feature, string Field) Key, int? Value)> Entries)> games;
        List<(string Name, RegistryValue Value)> umd;
        lock (_gate)
        {
            features = [.. _features.Values];
            games = _games.Select(g => (g.Key, g.Value.Select(kv => (kv.Key, kv.Value)).ToList())).ToList();
            umd = [.. _umd.Values];
        }

        var result = new List<TweakDefinition>();
        foreach (var f in features)
            if (_settings.IsAvailable && _settings.IsSupported(f.Feature)) result.Add(BuildFeature(f));
        if (_profiles.IsAvailable)
            foreach (var (exe, entries) in games) result.Add(BuildGame(exe, entries));
        if (_adapter.UmdKeyPath is { } path)
            foreach (var (name, value) in umd) result.Add(BuildUmd(path, name, value));
        return result;
    }

    private int Count => _features.Count + _games.Values.Sum(g => g.Count) + _umd.Count;

    private void Add(bool replacing, Action store)
    {
        if (!replacing && Count >= MaxRequests)
            throw new InvalidOperationException($"ApexRig is already tracking too many AMD changes ({MaxRequests}). Apply or undo some first.");
        store();
        Persist();
    }

    private AmdProfileProperty GameProperty(AmdFeature feature, string field) =>
        _properties.TryGetValue((feature, field), out var p) ? p
            : throw new ArgumentException($"ApexRig doesn't know how to set {feature} {field} for a single game.", nameof(field));

    private void StoreGame(string exe, AmdFeature feature, string field, int? value)
    {
        if (!_profiles.IsAvailable) throw new InvalidOperationException("AMD game profiles aren't available: " + _profiles.UnavailableReason);
        var key = AmdExe.Normalize(exe);
        lock (_gate)
        {
            var exists = _games.TryGetValue(key, out var g) && g.ContainsKey((feature, field));
            Add(exists, () =>
            {
                if (g is null) _games[key] = g = new SortedDictionary<(AmdFeature, string), int?>();
                g[(feature, field)] = value;
            });
        }
    }

    private static void ValidateFeature(AmdFeatureState s)
    {
        var fields = AmdFeatures.Fields(s.Feature);
        if (s.Values.Count != fields.Count || !fields.All(s.Values.ContainsKey))
            throw new ArgumentException($"{s.Feature} needs exactly these values: {string.Join(", ", fields)}.", nameof(s));
    }

    private static void ValidateUmd(string name, RegistryValue value)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > MaxUmdName || name.Any(char.IsControl))
            throw new ArgumentException("Not a valid setting name.", nameof(name));
        if (value.Kind is not (RegKind.DWord or RegKind.String or RegKind.Binary))
            throw new ArgumentException("Only number, text and binary settings can be changed.", nameof(value));
    }

    private void TryRestore(PersistedRequest e)
    {
        try
        {
            switch (e.Kind)
            {
                case "feature" when Enum.TryParse<AmdFeature>(e.Feature, out var f) && Enum.IsDefined(f) && e.Values is not null:
                    var state = new AmdFeatureState(f, new Dictionary<string, int>(e.Values));
                    ValidateFeature(state);
                    _features[f] = state;
                    break;
                case "game" when Enum.TryParse<AmdFeature>(e.Feature, out var gf) && Enum.IsDefined(gf) && e.Field is not null
                                 && _properties.TryGetValue((gf, e.Field), out var prop) && (e.Value is null || prop.Values.ContainsKey(e.Value.Value)):
                    var exe = AmdExe.Normalize(e.Exe ?? "");
                    if (!_games.TryGetValue(exe, out var g)) _games[exe] = g = new SortedDictionary<(AmdFeature, string), int?>();
                    g[(gf, e.Field)] = e.Value;
                    break;
                case "umd" when e.Name is not null && FromData(e.RegKind, e.Data) is { } v:
                    ValidateUmd(e.Name, v);
                    _umd[e.Name] = (e.Name, v);
                    break;
            }
        }
        catch (ArgumentException) { }   // a bad entry is dropped, the rest load
    }

    private void Persist() => _store?.Save(
        _features.Values.Select(f => new PersistedRequest("feature", f.Feature.ToString(), new Dictionary<string, int>(f.Values), null, null, null, null, null, null))
        .Concat(_games.SelectMany(g => g.Value.Select(kv =>
            new PersistedRequest("game", kv.Key.Feature.ToString(), null, g.Key, kv.Key.Field, kv.Value, null, null, null))))
        .Concat(_umd.Values.Select(u => new PersistedRequest("umd", null, null, null, null, null, u.Name, u.Value.Kind.ToString(), ToData(u.Value)))));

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

    private TweakDefinition BuildFeature(AmdFeatureState f)
    {
        var c = _curated.GetValueOrDefault(f.Feature);
        var title = c?.Title ?? f.Feature.ToString();
        return Tweak(GlobalId(f.Feature), $"{title} → {Describe(f.Feature, f.Values.Select(kv => (kv.Key, (int?)kv.Value)))}",
            "System-wide", c?.Tier ?? Tier.Advanced, c?.Evidence ?? Evidence.Reported, RestartKind.None,
            c?.Description ?? "An AMD driver setting.", (c?.Implications ?? "") + " Applies to every game right away.", null,
            [new AmdFeatureAction(f)]);
    }

    private TweakDefinition BuildGame(string exe, List<((AmdFeature Feature, string Field) Key, int? Value)> entries)
    {
        var existing = _profiles.ProfileFor(exe);
        var own = ProfileNameFor(exe);
        var profile = existing?.Name ?? own;
        var actions = new List<TweakAction>();
        // Kept while ApexRig's own profile exists, so the tweak's actions (and revert) don't change after the apply.
        if (existing is null || existing.Name == own) actions.Add(new AmdProfileCreateAction(exe, own));
        foreach (var ((feature, field), value) in entries)
        {
            var p = _properties[(feature, field)];
            actions.Add(new AmdPropertyAction(profile, p.Property, value is { } v ? p.Values[v] : null));
        }
        return Tweak(GameId(exe), $"{exe}: {Describe(entries)}", exe, Tier.Advanced, Evidence.Reported, RestartKind.None,
            "Per-game AMD driver settings. AMD doesn't document these profile settings; ApexRig uses the names community tools use.",
            "Takes effect the next time the game starts. Radeon Software may not show changes made here.", null, actions);
    }

    private TweakDefinition BuildUmd(string path, string name, RegistryValue value)
    {
        var known = _umdNames.GetValueOrDefault(name);
        var shown = value.Data switch
        {
            byte[] b when UmdText.Decode(b) is { } text => $"\"{text}\"",
            byte[] b => Convert.ToHexString(b),
            var o => o.ToString(),
        };
        return Tweak(UmdId(name), $"{name} → {shown}", "Raw driver settings", Tier.Critical, Evidence.Reported, RestartKind.Reboot,
            known?.Title ?? "A raw AMD driver setting. ApexRig has no notes for it; change it only if you know what it does.",
            "AMD doesn't document these settings. A wrong value can make games misbehave or the driver fail to start.",
            "Undo this change from History. If Windows won't show a picture, start in Safe Mode and undo it there.",
            [new RegistrySetAction(RegHive.Machine, path, name, value, null)]);
    }

    private string Describe(List<((AmdFeature Feature, string Field) Key, int? Value)> entries) =>
        string.Join(", ", entries.Select(e => $"{_curated.GetValueOrDefault(e.Key.Feature)?.Title ?? e.Key.Feature.ToString()} {e.Key.Field} → {Label(e.Key.Feature, e.Key.Field, e.Value)}"));

    private string Describe(AmdFeature f, IEnumerable<(string Field, int? Value)> values) =>
        string.Join(", ", values.Select(v => $"{v.Field} {Label(f, v.Field, v.Value)}"));

    private string Label(AmdFeature f, string field, int? value) =>
        value is not { } v ? "driver default"
            : _curated.GetValueOrDefault(f)?.ValueLabels.GetValueOrDefault(field)?.GetValueOrDefault(v) ?? v.ToString(CultureInfo.InvariantCulture);

    private static TweakDefinition Tweak(string id, string title, string sub, Tier tier, Evidence evidence, RestartKind restart,
        string description, string implications, string? recovery, IReadOnlyList<TweakAction> actions) =>
        new(Id: id, Title: title, Category: Category, Subcategory: sub, Tags: ["amd"], Tier: tier, Evidence: evidence,
            Reversibility: Reversibility.Exact, Restart: restart, Description: description, Implications: implications.Trim(),
            Breaks: [], DependsOn: [], ConflictsWith: [], Affects: [],
            AppliesTo: new AppliesTo(AppliesTo.DefaultMinBuild, null, null, []), Recovery: recovery, Warnings: [], Actions: actions);

    private static string Hash(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..10];
}
