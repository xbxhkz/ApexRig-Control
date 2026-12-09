using ApexRig.Core.Platform;

namespace ApexRig.Core.Tests.Fakes;

/// <summary>
/// In-memory IGCL. Every feature is supported (0..1000, per-app, no conflicts) unless configured otherwise. A per-app
/// read of an app without its own value returns the global value, as IGCL is expected to.
/// </summary>
public sealed class FakeIntelSettings : IIntelSettings
{
    public Dictionary<IntelFeature, int> Global { get; } = Enum.GetValues<IntelFeature>().ToDictionary(f => f, _ => 0);
    public Dictionary<string, Dictionary<IntelFeature, int>> PerApp { get; } = new(StringComparer.Ordinal);
    public Dictionary<IntelFeature, IntelFeatureInfo> Info { get; } = Enum.GetValues<IntelFeature>()
        .ToDictionary(f => f, f => new IntelFeatureInfo(f, true, [], 0, 1000, null, false));
    public HashSet<IntelFeature> Unsupported { get; } = [];
    public List<string> Calls { get; } = [];
    public bool FailNextWrite { get; set; }

    /// <summary>Runs after every successful write: lets a test act as the driver (e.g. switching a conflicting feature off).</summary>
    public Action<FakeIntelSettings, IntelFeature, string?, int>? OnWrite { get; set; }

    public bool IsAvailable { get; set; } = true;
    public string? UnavailableReason { get; set; }
    public string AdapterName { get; set; } = "Intel(R) Graphics";
    public bool IsDiscrete { get; set; }
    public bool CanList { get; set; } = true;
    public bool CanRemoveApp { get; set; } = true;
    public bool PerAppNeedsSwitch { get; set; }
    public bool PerAppSwitchOn { get; set; }

    public IReadOnlyList<IntelFeatureInfo> Supported() =>
        IsAvailable ? Info.Values.Where(i => !Unsupported.Contains(i.Feature)).OrderBy(i => i.Feature).ToList() : [];

    private void Check(IntelFeature f)
    {
        if (!IsAvailable || Unsupported.Contains(f)) throw new InvalidOperationException($"{f} isn't supported.");
    }

    public int Read(IntelFeature f, string? app)
    {
        Calls.Add($"read {f} {app}");
        Check(f);
        return app is not null && PerApp.TryGetValue(app, out var a) && a.TryGetValue(f, out var v) ? v : Global[f];
    }

    public void Write(IntelFeature f, string? app, int value)
    {
        Calls.Add($"write {f} {app} {value}");
        Check(f);
        if (FailNextWrite)
        {
            FailNextWrite = false;
            throw new InvalidOperationException("The driver refused the write.");
        }
        if (app is null) Global[f] = value;
        else
        {
            if (!PerApp.TryGetValue(app, out var a)) PerApp[app] = a = [];
            a[f] = value;
        }
        OnWrite?.Invoke(this, f, app, value);
    }

    public bool HasEntry(string app) => PerApp.ContainsKey(app);

    public IReadOnlyList<string>? Apps() => CanList ? PerApp.Keys.Order(StringComparer.Ordinal).ToList() : null;

    public void RemoveApp(string app)
    {
        Calls.Add($"remove {app}");
        if (!CanRemoveApp) throw new InvalidOperationException("Intel's library can't remove an application's settings.");
        PerApp.Remove(app);
    }

    public void SetPerAppSwitch(bool on)
    {
        Calls.Add($"switch {on}");
        PerAppSwitchOn = on;
    }
}

public sealed class FakeIntelAdapter : IIntelAdapter
{
    public const string Path = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0003";
    public bool IsPresent { get; set; } = true;
    public string? DeviceName { get; set; } = "Intel(R) Graphics";
    public string? ClassKeyPath => IsPresent ? Path : null;
    public List<IntelRawValue> Raw { get; } = [];
    public IReadOnlyList<IntelRawValue> Values() => IsPresent ? Raw : [];
}
