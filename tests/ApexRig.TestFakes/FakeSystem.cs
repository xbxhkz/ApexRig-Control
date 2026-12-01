using ApexRig.Core.Catalog;
using ApexRig.Core.Platform;

namespace ApexRig.Core.Tests.Fakes;

public sealed class FakeRegistry : IRegistryAccess
{
    private readonly Dictionary<(RegHive, string, string), RegistryValue> _values = new();
    public Func<RegHive, string, string, Exception?> WriteFault { get; set; } = (_, _, _) => null;

    private static (RegHive, string, string) K(RegHive h, string p, string n) => (h, p.ToUpperInvariant(), n.ToUpperInvariant());

    public RegistryValue? Read(RegHive hive, string path, string name) => _values.GetValueOrDefault(K(hive, path, name));

    public void Write(RegHive hive, string path, string name, RegistryValue value)
    {
        if (WriteFault(hive, path, name) is { } ex) throw ex;
        _values[K(hive, path, name)] = value;
    }

    public void Delete(RegHive hive, string path, string name) => _values.Remove(K(hive, path, name));

    public void Seed(RegHive hive, string path, string name, RegistryValue v) => _values[K(hive, path, name)] = v;
}

public sealed class FakeServices : IServiceAccess
{
    public Dictionary<string, ServiceStart> StartTypes { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Stopped { get; } = [];
    public List<string> Started { get; } = [];

    public ServiceStart? GetStartType(string name) => StartTypes.TryGetValue(name, out var s) ? s : null;

    public void SetStartType(string name, ServiceStart s)
    {
        if (!StartTypes.ContainsKey(name)) throw new InvalidOperationException($"service {name} not found");
        StartTypes[name] = s;
    }

    public void Stop(string name) => Stopped.Add(name);

    public void Start(string name) => Started.Add(name);
}

public sealed class FakeTasks : IScheduledTaskAccess
{
    public Dictionary<string, bool> Tasks { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool? IsEnabled(string taskPath) => Tasks.TryGetValue(taskPath, out var e) ? e : null;

    public void SetEnabled(string taskPath, bool enabled)
    {
        if (!Tasks.ContainsKey(taskPath)) throw new InvalidOperationException($"task {taskPath} not found");
        Tasks[taskPath] = enabled;
    }
}

public sealed class FakeShell : IShellControl
{
    public int Restarts { get; private set; }
    public void RestartExplorer() => Restarts++;
}
