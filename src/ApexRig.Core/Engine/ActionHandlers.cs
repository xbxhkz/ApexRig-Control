using ApexRig.Core.Catalog;
using ApexRig.Core.Platform;

namespace ApexRig.Core.Engine;

public sealed class TargetMissingException(string target) : Exception($"'{target}' was not found on this PC")
{
    public string Target { get; } = target;
}

public interface IActionHandler
{
    ActionState Detect(TweakAction a);

    /// <exception cref="TargetMissingException">when the target does not exist.</exception>
    ActionSnapshot Capture(TweakAction a);

    void Apply(TweakAction a);
    void Restore(ActionSnapshot s);

    /// <summary>Writes the action's WindowsDefault (a null registry default deletes the value).</summary>
    void ApplyDefault(TweakAction a);
}

/// <summary>Routes each typed action to the matching Windows access interface.</summary>
public sealed class ActionDispatcher(IRegistryAccess registry, IServiceAccess services, IScheduledTaskAccess tasks) : IActionHandler
{
    private readonly IServiceAccess _services = services;
    private readonly IScheduledTaskAccess _tasks = tasks;

    public ActionState Detect(TweakAction a) => a switch
    {
        RegistrySetAction r => Equals(registry.Read(r.Hive, r.Path, r.Name), r.Value) ? ActionState.Applied : ActionState.NotApplied,
        RegistryDeleteAction r => registry.Read(r.Hive, r.Path, r.Name) is null ? ActionState.Applied : ActionState.NotApplied,
        _ => throw Unsupported(a),
    };

    public ActionSnapshot Capture(TweakAction a) => a switch
    {
        RegistrySetAction r => new RegistrySnapshot(r.Hive, r.Path, r.Name, registry.Read(r.Hive, r.Path, r.Name)),
        RegistryDeleteAction r => new RegistrySnapshot(r.Hive, r.Path, r.Name, registry.Read(r.Hive, r.Path, r.Name)),
        _ => throw Unsupported(a),
    };

    public void Apply(TweakAction a)
    {
        switch (a)
        {
            case RegistrySetAction r: registry.Write(r.Hive, r.Path, r.Name, r.Value); break;
            case RegistryDeleteAction r: registry.Delete(r.Hive, r.Path, r.Name); break;
            default: throw Unsupported(a);
        }
    }

    public void Restore(ActionSnapshot s)
    {
        switch (s)
        {
            case RegistrySnapshot r: SetOrDelete(r.Hive, r.Path, r.Name, r.Original); break;
            default: throw new NotSupportedException($"unsupported snapshot {s.GetType().Name}");
        }
    }

    public void ApplyDefault(TweakAction a)
    {
        switch (a)
        {
            case RegistrySetAction r: SetOrDelete(r.Hive, r.Path, r.Name, r.WindowsDefault); break;
            case RegistryDeleteAction r: SetOrDelete(r.Hive, r.Path, r.Name, r.WindowsDefault); break;
            default: throw Unsupported(a);
        }
    }

    private void SetOrDelete(RegHive hive, string path, string name, RegistryValue? value)
    {
        if (value is null) registry.Delete(hive, path, name);
        else registry.Write(hive, path, name, value);
    }

    private static NotSupportedException Unsupported(TweakAction a) => new($"unsupported action {a.GetType().Name}");
}
