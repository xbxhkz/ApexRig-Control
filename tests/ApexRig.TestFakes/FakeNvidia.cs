using ApexRig.Core.Platform;

namespace ApexRig.Core.Tests.Fakes;

/// <summary>In-memory NVIDIA profiles: profile → (setting id → value) for settings the profile sets.</summary>
public sealed class FakeNvidia : INvidiaDrs
{
    public const string Global = "Base Profile";

    /// <summary>Case-sensitive, like the driver's FindProfileByName (real drivers ship 'Kenshi' and 'kenshi').</summary>
    public Dictionary<string, Dictionary<uint, uint>> Values { get; } = new(StringComparer.Ordinal)
    {
        [Global] = [],
        ["Cyberpunk 2077"] = [],
    };

    /// <summary>Driver defaults per setting id (applies to every profile).</summary>
    public Dictionary<uint, uint> Defaults { get; } = [];

    /// <summary>Non-DWORD settings by id (reported as String, never writable).</summary>
    public HashSet<uint> StringSettings { get; } = [];

    public List<NvidiaAvailableSetting> Available { get; } = [];
    public List<string> Calls { get; } = [];
    public bool Enabled { get; set; } = true;

    public bool IsAvailable => Enabled;
    public string? UnavailableReason => Enabled ? null : "fake: unavailable";
    public string GlobalProfileName() => Global;

    public IReadOnlyList<NvidiaProfile> Profiles() =>
        Values.Select(p => new NvidiaProfile(p.Key, true, p.Key == Global ? 0 : 1, p.Value.Count)).ToList();

    public IReadOnlyList<NvidiaSetting> Settings(string profile) =>
        Values.TryGetValue(profile, out var s)
            ? s.Select(kv => StringSettings.Contains(kv.Key)
                    ? new NvidiaSetting(kv.Key, null, NvidiaSettingType.String, null, null, true, NvidiaValueSource.Profile)
                    : new NvidiaSetting(kv.Key, null, NvidiaSettingType.Dword, kv.Value,
                        Defaults.TryGetValue(kv.Key, out var d) ? d : null, true, NvidiaValueSource.Profile))
                .ToList()
            : [];

    public IReadOnlyList<NvidiaAvailableSetting> AvailableSettings() => Available;

    public (uint? Value, bool IsSet)? Read(string profile, uint id) =>
        Values.TryGetValue(profile, out var s) ? s.TryGetValue(id, out var v) ? (v, true) : (null, false) : null;

    public void Write(string profile, uint id, uint value)
    {
        if (!Values.TryGetValue(profile, out var s)) throw new InvalidOperationException($"no profile '{profile}'");
        s[id] = value;
        Calls.Add($"write {profile} 0x{id:X8}={value}");
    }

    public void Unset(string profile, uint id)
    {
        if (!Values.TryGetValue(profile, out var s)) throw new InvalidOperationException($"no profile '{profile}'");
        s.Remove(id);
        Calls.Add($"unset {profile} 0x{id:X8}");
    }
}
