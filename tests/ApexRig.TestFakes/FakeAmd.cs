using ApexRig.Core.Platform;

namespace ApexRig.Core.Tests.Fakes;

/// <summary>In-memory ADLX settings. Every feature is supported with 0..1000 ranges unless configured otherwise.</summary>
public sealed class FakeAmdSettings : IAmdSettings
{
    public Dictionary<AmdFeature, AmdFeatureState> State { get; } = Enum.GetValues<AmdFeature>()
        .ToDictionary(f => f, f => new AmdFeatureState(f, AmdFeatures.Fields(f).ToDictionary(x => x, _ => 0)));
    public HashSet<AmdFeature> Unsupported { get; } = [];
    public List<AmdFeatureState> Writes { get; } = [];
    public bool FailNextWrite { get; set; }
    public int ShaderCacheResets { get; private set; }

    /// <summary>Runs after each write, so a test can act like the driver (e.g. turn Chill off when Anti-Lag goes on).</summary>
    public Action<FakeAmdSettings, AmdFeatureState>? OnWrite { get; set; }

    public bool IsAvailable { get; set; } = true;
    public string? UnavailableReason { get; set; }
    public string GpuName { get; set; } = "AMD Radeon RX 9070 XT";

    public bool IsSupported(AmdFeature f) => IsAvailable && !Unsupported.Contains(f);

    public IReadOnlyList<AmdFieldRange> Ranges(AmdFeature f) =>
        AmdFeatures.Fields(f).Select(x => x == "enabled" ? new AmdFieldRange(x, 0, 1, 1, [0, 1]) : new AmdFieldRange(x, 0, 1000, 1, null)).ToList();

    public AmdFeatureState Read(AmdFeature f) =>
        IsSupported(f) ? State[f] : throw new InvalidOperationException($"{f} is not supported");

    public void Write(AmdFeatureState s)
    {
        if (!IsSupported(s.Feature)) throw new InvalidOperationException($"{s.Feature} is not supported");
        if (FailNextWrite) { FailNextWrite = false; throw new InvalidOperationException("driver refused"); }
        State[s.Feature] = s;
        Writes.Add(s);
        OnWrite?.Invoke(this, s);
    }

    public void ResetShaderCache()
    {
        if (!IsAvailable) throw new InvalidOperationException("unavailable");
        ShaderCacheResets++;
    }

    public static AmdFeatureState S(AmdFeature f, params (string Field, int Value)[] values) =>
        new(f, values.ToDictionary(v => v.Field, v => v.Value));
}

/// <summary>In-memory ADL application profiles. Profile names are exact (ordinal); executables are normalised.</summary>
public sealed class FakeAmdProfiles : IAmdProfiles
{
    public sealed class Profile(string name, bool predefined)
    {
        public string Name { get; } = name;
        public bool IsPredefined { get; } = predefined;
        public List<string> Executables { get; } = [];
        public Dictionary<string, string> Properties { get; } = new(StringComparer.Ordinal);
    }

    public Dictionary<string, Profile> All { get; } = new(StringComparer.Ordinal);
    public bool FailNextWrite { get; set; }
    public bool IsAvailable { get; set; } = true;
    public string? UnavailableReason { get; set; }

    public Profile Add(string name, bool predefined, params string[] exes)
    {
        var p = new Profile(name, predefined);
        p.Executables.AddRange(exes.Select(AmdExe.Normalize));
        All[name] = p;
        return p;
    }

    public IReadOnlyList<AmdAppProfile> Profiles() =>
        All.Values.Select(p => new AmdAppProfile(p.Name, p.Executables.ToList(), p.IsPredefined)).ToList();

    public AmdAppProfile? ProfileFor(string exe) =>
        Profiles().FirstOrDefault(p => p.Executables.Contains(AmdExe.Normalize(exe)));

    public string? ReadProperty(string profile, string property) =>
        All.TryGetValue(profile, out var p) && p.Properties.TryGetValue(property, out var v) ? v : null;

    public void WriteProperty(string profile, string property, string value) => Get(profile).Properties[property] = Check(value);
    public void RemoveProperty(string profile, string property) { Check(""); Get(profile).Properties.Remove(property); }

    public void CreateProfile(string profile, string exe)
    {
        Check("");
        if (All.ContainsKey(profile)) throw new InvalidOperationException("exists");
        Add(profile, false, exe);
    }

    public void DeleteProfile(string profile)
    {
        Check("");
        if (!All.Remove(profile)) throw new InvalidOperationException("missing");
    }

    private Profile Get(string profile) => All.TryGetValue(profile, out var p) ? p : throw new InvalidOperationException("no profile");

    private T Check<T>(T value)
    {
        if (!IsAvailable) throw new InvalidOperationException("unavailable");
        if (FailNextWrite) { FailNextWrite = false; throw new InvalidOperationException("driver refused"); }
        return value;
    }
}

public sealed class FakeAmdAdapter : IAmdAdapter
{
    public const string Path = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0001\UMD";
    public bool IsPresent { get; set; } = true;
    public string? DeviceName { get; set; } = "AMD Radeon RX 9070 XT";
    public string? UmdKeyPath => IsPresent ? Path : null;
    public List<AmdRawValue> Values { get; } = [];
    public IReadOnlyList<AmdRawValue> UmdValues() => IsPresent ? Values : [];
}

public sealed class FakeAmdCards : ApexRig.Core.AmdDriver.IAmdCardInfo
{
    public List<ApexRig.Core.AmdDriver.AmdCard> Cards { get; } = [];
    public IReadOnlyList<ApexRig.Core.AmdDriver.AmdCard> All() => Cards;
}
