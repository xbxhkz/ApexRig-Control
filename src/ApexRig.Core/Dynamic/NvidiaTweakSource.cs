using System.Security.Cryptography;
using System.Text;
using ApexRig.Core.Catalog;
using ApexRig.Core.Nvidia;
using ApexRig.Core.Platform;

namespace ApexRig.Core.Dynamic;

/// <summary>
/// Turns the NVIDIA driver settings the user asked to change on the NVIDIA page into ordinary tweaks, so they get
/// preview, restore point, journal and revert like everything else. Requests persist across restarts.
/// </summary>
public sealed class NvidiaTweakSource : IDynamicTweakSource
{
    public const string Category = "NVIDIA driver settings";
    public const int MaxProfileName = 2047;

    /// <summary>On-disk form of one request. Value null = reset to the driver default.</summary>
    public sealed record PersistedRequest(string Profile, uint SettingId, uint? Value);

    private readonly INvidiaDrs _drs;
    private readonly Dictionary<uint, NvidiaCuratedSetting> _curated;
    private readonly Dictionary<uint, NvidiaSettingName> _names;
    private readonly DynamicRequestFile? _store;
    private readonly Dictionary<(string Profile, uint Id), uint?> _requests = new(new KeyComparer());
    private readonly Lock _gate = new();
    private Dictionary<uint, string>? _driverNames;

    public NvidiaTweakSource(INvidiaDrs drs, IReadOnlyList<NvidiaCuratedSetting> curated, IReadOnlyList<NvidiaSettingName> names,
        DynamicRequestFile? store = null)
    {
        _drs = drs;
        _curated = curated.ToDictionary(c => c.Id);
        _names = names.ToDictionary(n => n.Id);
        _store = store;
        foreach (var e in store?.Load<PersistedRequest>() ?? [])
            if (IsValidProfileName(e.Profile)) _requests[(e.Profile, e.SettingId)] = e.Value;   // untrusted file: re-validate
    }

    public static string IdFor(string profile, uint settingId) =>
        $"nvidia.{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(profile.ToUpperInvariant())))[..10]}.{settingId:x8}";

    public static bool IsValidProfileName(string? profile) =>
        !string.IsNullOrEmpty(profile) && profile.Length <= MaxProfileName && !profile.Any(char.IsControl);

    /// <exception cref="ArgumentException">bad profile name, or the setting isn't a DWORD.</exception>
    /// <exception cref="InvalidOperationException">the profile doesn't exist.</exception>
    public void Request(string profile, uint settingId, uint value) => Store(profile, settingId, value);

    /// <summary>Requests "reset to driver default" (the profile stops setting its own value).</summary>
    public void RequestUnset(string profile, uint settingId) => Store(profile, settingId, null);

    public void Forget(string profile, uint settingId)
    {
        lock (_gate)
            if (_requests.Remove((profile, settingId))) Persist();
    }

    public IReadOnlyList<TweakDefinition> Generate()
    {
        List<KeyValuePair<(string Profile, uint Id), uint?>> requests;
        lock (_gate) requests = [.. _requests];
        if (requests.Count == 0) return [];
        if (!_drs.IsAvailable) return [];

        var result = new List<TweakDefinition>();
        foreach (var ((profile, id), value) in requests)
        {
            if (_drs.Read(profile, id) is null) continue;   // profile renamed/removed: its tweak disappears
            result.Add(Build(profile, id, value));
        }
        return result;
    }

    private void Store(string profile, uint id, uint? value)
    {
        if (!IsValidProfileName(profile))
            throw new ArgumentException($"Profile names must be 1–{MaxProfileName} characters without control characters.", nameof(profile));
        var current = _drs.Read(profile, id) ?? throw new InvalidOperationException($"There's no NVIDIA profile named '{profile}'.");
        if (_drs.Settings(profile).FirstOrDefault(s => s.Id == id) is { Type: not NvidiaSettingType.Dword })
            throw new ArgumentException("Only number (DWORD) settings can be changed.", nameof(id));

        lock (_gate)
        {
            var matches = value is { } v ? current.IsSet && current.Value == v : !current.IsSet;
            if (matches && !_requests.ContainsKey((profile, id))) return;   // nothing to change, nothing changed before
            _requests[(profile, id)] = value;   // kept once made: it may already be applied and journaled
            Persist();
        }
    }

    private void Persist() => _store?.Save(_requests.Select(kv => new PersistedRequest(kv.Key.Profile, kv.Key.Id, kv.Value)));

    private TweakDefinition Build(string profile, uint id, uint? value)
    {
        var curated = _curated.GetValueOrDefault(id);
        var name = curated?.Title ?? DriverName(id) ?? _names.GetValueOrDefault(id)?.Name ?? $"Unknown setting 0x{id:X8}";
        var labels = curated?.Values is { Count: > 0 } cv ? cv : _names.GetValueOrDefault(id)?.Values ?? [];
        var target = value is { } v ? labels.FirstOrDefault(l => l.Value == v).Label ?? $"0x{v:X8}" : "driver default";

        return new TweakDefinition(
            Id: IdFor(profile, id), Title: $"{profile}: {name} → {target}", Category: Category, Subcategory: profile,
            Tags: ["nvidia", $"0x{id:x8}"], Tier: curated?.Tier ?? Tier.Advanced, Evidence: curated?.Evidence ?? Evidence.Reported,
            Reversibility: Reversibility.Exact, Restart: RestartKind.None,
            Description: curated?.Description ?? "A driver profile setting. ApexRig has no notes for it; change it only if you know what it does.",
            Implications: (curated is null ? "" : curated.Implications + " ") + "Takes effect the next time the game (or app) starts.",
            Breaks: [], DependsOn: [], ConflictsWith: [], Affects: [],
            AppliesTo: new AppliesTo(AppliesTo.DefaultMinBuild, null, null, []),
            Recovery: curated?.Recovery, Warnings: [],
            Actions: [value is { } val ? new NvidiaSettingAction(profile, id, val) : new NvidiaUnsetAction(profile, id)]);
    }

    private string? DriverName(uint id)
    {
        _driverNames ??= _drs.AvailableSettings().GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.First().Name);
        return _driverNames.GetValueOrDefault(id);
    }

    private sealed class KeyComparer : IEqualityComparer<(string Profile, uint Id)>
    {
        public bool Equals((string Profile, uint Id) a, (string Profile, uint Id) b) =>
            a.Id == b.Id && string.Equals(a.Profile, b.Profile, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Profile, uint Id) k) => HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(k.Profile), k.Id);
    }
}
