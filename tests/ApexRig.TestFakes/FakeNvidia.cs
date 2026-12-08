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

    /// <summary>NVIDIA's predefined per-profile values (not user-set; they come back after Unset).</summary>
    public Dictionary<string, Dictionary<uint, uint>> Predefined { get; } = new(StringComparer.Ordinal);

    /// <summary>Driver defaults per setting id (applies to every profile).</summary>
    public Dictionary<uint, uint> Defaults { get; } = [];

    /// <summary>Non-DWORD settings by id (reported as String, never writable).</summary>
    public HashSet<uint> StringSettings { get; } = [];

    public List<NvidiaAvailableSetting> Available { get; } = [];
    public List<string> Calls { get; } = [];
    public bool Enabled { get; set; } = true;
    /// <summary>Read throws, as NvAPI does when the driver refuses.</summary>
    public bool ReadFails { get; set; }

    public bool IsAvailable => Enabled;
    public string? UnavailableReason => Enabled ? null : "fake: unavailable";
    public string GlobalProfileName() => Global;

    public IReadOnlyList<NvidiaProfile> Profiles() =>
        Values.Select(p => new NvidiaProfile(p.Key, true, p.Key == Global ? 0 : 1, p.Value.Count)).ToList();

    public IReadOnlyList<NvidiaSetting> Settings(string profile)
    {
        if (!Values.TryGetValue(profile, out var user)) return [];
        var pre = Predefined.GetValueOrDefault(profile) ?? [];
        return user.Keys.Concat(pre.Keys).Distinct().Select(id =>
        {
            var isSet = user.TryGetValue(id, out var v) || !pre.TryGetValue(id, out v);
            return StringSettings.Contains(id)
                ? new NvidiaSetting(id, null, NvidiaSettingType.String, null, null, isSet, NvidiaValueSource.Profile)
                : new NvidiaSetting(id, null, NvidiaSettingType.Dword, v, Defaults.TryGetValue(id, out var d) ? d : null, isSet,
                    NvidiaValueSource.Profile);
        }).ToList();
    }

    public IReadOnlyList<NvidiaAvailableSetting> AvailableSettings() => Available;

    public (uint? Value, bool IsSet)? Read(string profile, uint id)
    {
        if (ReadFails) throw new InvalidOperationException("fake: the driver refused");
        if (!Values.TryGetValue(profile, out var s)) return null;
        if (s.TryGetValue(id, out var v)) return (v, true);
        return Predefined.GetValueOrDefault(profile)?.TryGetValue(id, out var p) == true ? (p, false) : (null, false);
    }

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
