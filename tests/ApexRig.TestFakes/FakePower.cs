using ApexRig.Core.Platform;

namespace ApexRig.Core.Tests.Fakes;

/// <summary>In-memory power plans: scheme → (subgroup, setting) → (ac, dc).</summary>
public sealed class FakePower : IPowerAccess
{
    public static readonly Guid Balanced = Guid.Parse("381b4222-f694-41f0-9685-ff5bb260df2e");
    public static readonly Guid HighPerformance = Guid.Parse("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    public static readonly Guid Ultimate = Guid.Parse("e9a42b02-d5df-448d-aa00-03f14749eb61");

    public Dictionary<Guid, string> Names { get; } = new() { [Balanced] = "Balanced", [HighPerformance] = "High performance" };
    public Dictionary<(Guid Scheme, Guid Sub, Guid Setting), (uint Ac, uint Dc)> Values { get; } = new();
    public HashSet<(Guid Sub, Guid Setting)> Hidden { get; } = [];
    public Guid Active { get; set; } = Balanced;
    public bool UltimateAvailable { get; set; } = true;
    public List<string> Calls { get; } = [];

    public IReadOnlyList<PowerScheme> Schemes() => Names.Select(n => new PowerScheme(n.Key, n.Value, n.Key == Active)).ToList();
    public Guid ActiveScheme() => Active;

    public (uint Ac, uint Dc)? Read(Guid scheme, Guid subgroup, Guid setting) =>
        Names.ContainsKey(scheme) && Values.TryGetValue((scheme, subgroup, setting), out var v) ? v : null;

    public void Write(Guid scheme, Guid subgroup, Guid setting, uint ac, uint dc)
    {
        if (!Names.ContainsKey(scheme)) throw new InvalidOperationException("no such scheme");
        Values[(scheme, subgroup, setting)] = (ac, dc);
        Calls.Add($"write {scheme} {setting} {ac}/{dc}");
    }

    public PowerValueRange? Range(Guid subgroup, Guid setting) => new(0, 100, 1, "%", []);
    public bool? IsHidden(Guid subgroup, Guid setting) => Hidden.Contains((subgroup, setting));

    public void SetHidden(Guid subgroup, Guid setting, bool hidden)
    {
        if (hidden) Hidden.Add((subgroup, setting));
        else Hidden.Remove((subgroup, setting));
    }

    public Guid Duplicate(Guid source, string newName)
    {
        if (source == Ultimate && !UltimateAvailable) throw new InvalidOperationException("template unavailable");
        if (source != Ultimate && !Names.ContainsKey(source)) throw new InvalidOperationException("no such scheme");
        var id = Guid.NewGuid();
        Names[id] = newName;
        foreach (var (key, v) in Values.Where(kv => kv.Key.Scheme == source).ToList()) Values[(id, key.Sub, key.Setting)] = v;
        Calls.Add($"duplicate {source}");
        return id;
    }

    public void Rename(Guid scheme, string name) => Names[scheme] = name;

    public void Delete(Guid scheme)
    {
        Names.Remove(scheme);
        Calls.Add($"delete {scheme}");
    }

    public void Activate(Guid scheme) => Active = scheme;
}
