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

    /// <returns>Whether the target currently holds the action's WindowsDefault; null when the target is missing.</returns>
    bool? IsAtDefault(TweakAction a);
}

/// <summary>Routes each typed action to the matching Windows access interface.</summary>
public sealed class ActionDispatcher(IRegistryAccess registry, IServiceAccess services, IScheduledTaskAccess tasks, IPowerAccess power,
    INvidiaDrs nvidia, IAmdSettings amd, IAmdProfiles amdProfiles, IIntelSettings intel) : IActionHandler
{
    private readonly IAmdSettings _amd = amd;
    private readonly IIntelSettings _intel = intel;

    public ActionDispatcher(IRegistryAccess registry, IServiceAccess services, IScheduledTaskAccess tasks, IPowerAccess power,
        INvidiaDrs nvidia, IAmdSettings amd, IAmdProfiles amdProfiles)
        : this(registry, services, tasks, power, nvidia, amd, amdProfiles, NoIntelSettings.Instance) { }
    private readonly IAmdProfiles _amdProfiles = amdProfiles;

    public ActionDispatcher(IRegistryAccess registry, IServiceAccess services, IScheduledTaskAccess tasks, IPowerAccess power, INvidiaDrs nvidia)
        : this(registry, services, tasks, power, nvidia, NoAmdSettings.Instance, NoAmdProfiles.Instance) { }

    private readonly IServiceAccess _services = services;
    private readonly IScheduledTaskAccess _tasks = tasks;
    private readonly IPowerAccess _power = power;
    private readonly INvidiaDrs _nvidia = nvidia;

    public ActionDispatcher(IRegistryAccess registry, IServiceAccess services, IScheduledTaskAccess tasks)
        : this(registry, services, tasks, NoPowerAccess.Instance, NoNvidia.Instance) { }

    public ActionDispatcher(IRegistryAccess registry, IServiceAccess services, IScheduledTaskAccess tasks, IPowerAccess power)
        : this(registry, services, tasks, power, NoNvidia.Instance) { }

    private Guid Scheme(PowerSettingAction p) => p.Scheme ?? _power.ActiveScheme();

    public ActionState Detect(TweakAction a) => a switch
    {
        RegistrySetAction r => Equals(registry.Read(r.Hive, r.Path, r.Name), r.Value) ? ActionState.Applied : ActionState.NotApplied,
        RegistryDeleteAction r => registry.Read(r.Hive, r.Path, r.Name) is null ? ActionState.Applied : ActionState.NotApplied,
        ServiceStartAction s => _services.GetStartType(s.ServiceName) switch
        {
            null => ActionState.TargetMissing,
            var cur => cur == s.Target ? ActionState.Applied : ActionState.NotApplied,
        },
        ScheduledTaskAction t => _tasks.IsEnabled(t.TaskPath) switch
        {
            null => ActionState.TargetMissing,
            var cur => cur == t.Enabled ? ActionState.Applied : ActionState.NotApplied,
        },
        PowerSettingAction p => _power.Read(Scheme(p), p.Subgroup, p.Setting) switch
        {
            null => ActionState.TargetMissing,
            var (ac, dc) => ac == p.Ac && dc == p.Dc ? ActionState.Applied : ActionState.NotApplied,
        },
        NvidiaSettingAction n => _nvidia.Read(n.Profile, n.SettingId) switch
        {
            null => ActionState.TargetMissing,
            var (value, _) => value == n.Value ? ActionState.Applied : ActionState.NotApplied,
        },
        NvidiaUnsetAction u => _nvidia.Read(u.Profile, u.SettingId) switch
        {
            null => ActionState.TargetMissing,
            var (_, isSet) => isSet ? ActionState.NotApplied : ActionState.Applied,
        },
        AmdFeatureAction f => !_amd.IsSupported(f.Target.Feature) ? ActionState.TargetMissing
            : _amd.Read(f.Target.Feature) == f.Target ? ActionState.Applied : ActionState.NotApplied,
        AmdProfileCreateAction c => !_amdProfiles.IsAvailable ? ActionState.TargetMissing
            : ProfileExists(c.Profile) ? ActionState.Applied : ActionState.NotApplied,
        AmdPropertyAction p => !ProfileExists(p.Profile) ? ActionState.TargetMissing
            : _amdProfiles.ReadProperty(p.Profile, p.Property) == p.Value ? ActionState.Applied : ActionState.NotApplied,
        IntelFeatureAction f => IntelInfo(f.Feature, f.App) is null ? ActionState.TargetMissing
            : _intel.Read(f.Feature, f.App) == f.Value ? ActionState.Applied : ActionState.NotApplied,
        IntelAppEntryAction e => !_intel.IsAvailable ? ActionState.TargetMissing
            : _intel.HasEntry(e.App) ? ActionState.Applied : ActionState.NotApplied,
        IntelPerAppSwitchAction => !_intel.IsAvailable ? ActionState.TargetMissing
            : _intel.PerAppSwitchOn ? ActionState.Applied : ActionState.NotApplied,
        _ => throw Unsupported(a),
    };

    public ActionSnapshot Capture(TweakAction a) => a switch
    {
        RegistrySetAction r => new RegistrySnapshot(r.Hive, r.Path, r.Name, registry.Read(r.Hive, r.Path, r.Name)),
        RegistryDeleteAction r => new RegistrySnapshot(r.Hive, r.Path, r.Name, registry.Read(r.Hive, r.Path, r.Name)),
        ServiceStartAction s => new ServiceSnapshot(s.ServiceName,
            _services.GetStartType(s.ServiceName) ?? throw new TargetMissingException(s.ServiceName)),
        ScheduledTaskAction t => new TaskSnapshot(t.TaskPath,
            _tasks.IsEnabled(t.TaskPath) ?? throw new TargetMissingException(t.TaskPath)),
        PowerSettingAction p => CapturePower(p),
        NvidiaSettingAction n => CaptureNvidia(n.Profile, n.SettingId),
        NvidiaUnsetAction u => CaptureNvidia(u.Profile, u.SettingId),
        AmdFeatureAction f => CaptureAmd(f.Target.Feature),
        AmdProfileCreateAction c => _amdProfiles.IsAvailable
            ? new AmdProfileCreateSnapshot(c.Profile, ProfileExists(c.Profile))
            : throw new TargetMissingException("AMD game profiles"),
        AmdPropertyAction p => ProfileExists(p.Profile)
            ? new AmdPropertySnapshot(p.Profile, p.Property, _amdProfiles.ReadProperty(p.Profile, p.Property))
            : throw new TargetMissingException($"AMD profile '{p.Profile}'"),
        IntelFeatureAction f => CaptureIntel(f),
        IntelAppEntryAction e => _intel.IsAvailable
            ? new IntelAppEntrySnapshot(e.App, _intel.HasEntry(e.App))
            : throw new TargetMissingException("Intel graphics settings"),
        IntelPerAppSwitchAction => _intel.IsAvailable
            ? new IntelPerAppSwitchSnapshot(_intel.PerAppSwitchOn)
            : throw new TargetMissingException("Intel graphics settings"),
        _ => throw Unsupported(a),
    };

    public void Apply(TweakAction a)
    {
        switch (a)
        {
            case RegistrySetAction r: registry.Write(r.Hive, r.Path, r.Name, r.Value); break;
            case RegistryDeleteAction r: registry.Delete(r.Hive, r.Path, r.Name); break;
            case ServiceStartAction s:
                _services.SetStartType(s.ServiceName, s.Target);
                if (s.StopNow) _services.Stop(s.ServiceName);
                break;
            case ScheduledTaskAction t: _tasks.SetEnabled(t.TaskPath, t.Enabled); break;
            case PowerSettingAction p: _power.Write(Scheme(p), p.Subgroup, p.Setting, p.Ac, p.Dc); break;
            case NvidiaSettingAction n: _nvidia.Write(n.Profile, n.SettingId, n.Value); break;
            case NvidiaUnsetAction u: _nvidia.Unset(u.Profile, u.SettingId); break;
            case AmdFeatureAction f: _amd.Write(f.Target); break;
            case AmdProfileCreateAction c: if (!ProfileExists(c.Profile)) _amdProfiles.CreateProfile(c.Profile, c.Exe); break;
            case AmdPropertyAction p:
                if (p.Value is { } v) _amdProfiles.WriteProperty(p.Profile, p.Property, v);
                else _amdProfiles.RemoveProperty(p.Profile, p.Property);
                break;
            case IntelFeatureAction f: _intel.Write(f.Feature, f.App, f.Value); break;
            case IntelAppEntryAction: break;   // the entry appears with the program's first value; this only records whether it existed
            case IntelPerAppSwitchAction: if (!_intel.PerAppSwitchOn) _intel.SetPerAppSwitch(true); break;
            default: throw Unsupported(a);
        }
    }

    public void Restore(ActionSnapshot s)
    {
        switch (s)
        {
            case RegistrySnapshot r: SetOrDelete(r.Hive, r.Path, r.Name, r.Original); break;
            case ServiceSnapshot sv: SetAndStartIfAutomatic(sv.ServiceName, sv.Original); break;
            case TaskSnapshot t: _tasks.SetEnabled(t.TaskPath, t.OriginalEnabled); break;
            case PowerSnapshot p:
                // A deleted plan has nothing left to restore; report it as missing rather than failing every revert.
                if (_power.Read(p.Scheme, p.Subgroup, p.Setting) is null) throw new TargetMissingException($"power plan {p.Scheme}");
                _power.Write(p.Scheme, p.Subgroup, p.Setting, p.Ac, p.Dc);
                break;
            case NvidiaSnapshot n:
                // A profile removed by a driver update or the NVIDIA App has nothing left to restore.
                if (_nvidia.Read(n.Profile, n.SettingId) is null) throw new TargetMissingException($"NVIDIA profile '{n.Profile}'");
                if (n.OriginalValue is { } v) _nvidia.Write(n.Profile, n.SettingId, v);
                else _nvidia.Unset(n.Profile, n.SettingId);
                break;
            case AmdFeatureSnapshot f: RestoreAmd(f); break;
            case AmdProfileCreateSnapshot c:
                if (!c.Existed && ProfileExists(c.Profile)) _amdProfiles.DeleteProfile(c.Profile);
                break;
            case AmdPropertySnapshot p:
                if (!ProfileExists(p.Profile)) throw new TargetMissingException($"AMD profile '{p.Profile}'");
                if (p.Original is { } o) _amdProfiles.WriteProperty(p.Profile, p.Property, o);
                else if (_amdProfiles.ReadProperty(p.Profile, p.Property) is not null) _amdProfiles.RemoveProperty(p.Profile, p.Property);
                break;
            case IntelFeatureSnapshot f: RestoreIntel(f); break;
            case IntelAppEntrySnapshot e:
                // IGCL has no way to remove an entry on today's drivers: the values were already put back, the entry stays.
                if (!e.Existed && _intel.CanRemoveApp && _intel.HasEntry(e.App)) _intel.RemoveApp(e.App);
                break;
            case IntelPerAppSwitchSnapshot sw:
                if (!sw.WasOn && _intel.IsAvailable && _intel.PerAppSwitchOn) _intel.SetPerAppSwitch(false);
                break;
            default: throw new NotSupportedException($"unsupported snapshot {s.GetType().Name}");
        }
    }

    public void ApplyDefault(TweakAction a)
    {
        switch (a)
        {
            case RegistrySetAction r: SetOrDelete(r.Hive, r.Path, r.Name, r.WindowsDefault); break;
            case RegistryDeleteAction r: SetOrDelete(r.Hive, r.Path, r.Name, r.WindowsDefault); break;
            case ServiceStartAction s: SetAndStartIfAutomatic(s.ServiceName, s.WindowsDefault); break;
            case ScheduledTaskAction t: _tasks.SetEnabled(t.TaskPath, t.WindowsDefault); break;
            case PowerSettingAction p: _power.Write(Scheme(p), p.Subgroup, p.Setting, p.DefaultAc, p.DefaultDc); break;
            case NvidiaSettingAction n: _nvidia.Unset(n.Profile, n.SettingId); break;
            case NvidiaUnsetAction u: _nvidia.Unset(u.Profile, u.SettingId); break;
            case AmdFeatureAction or AmdProfileCreateAction or AmdPropertyAction: break;   // never part of Windows Defaults
            case IntelFeatureAction or IntelAppEntryAction or IntelPerAppSwitchAction: break;
            default: throw Unsupported(a);
        }
    }

    public bool? IsAtDefault(TweakAction a) => a switch
    {
        RegistrySetAction r => Equals(registry.Read(r.Hive, r.Path, r.Name), r.WindowsDefault),
        RegistryDeleteAction r => Equals(registry.Read(r.Hive, r.Path, r.Name), r.WindowsDefault),
        ServiceStartAction s => _services.GetStartType(s.ServiceName) is { } cur ? cur == s.WindowsDefault : null,
        ScheduledTaskAction t => _tasks.IsEnabled(t.TaskPath) is { } en ? en == t.WindowsDefault : null,
        PowerSettingAction p => _power.Read(Scheme(p), p.Subgroup, p.Setting) is { } v ? v.Ac == p.DefaultAc && v.Dc == p.DefaultDc : null,
        NvidiaSettingAction or NvidiaUnsetAction => null,   // never part of Windows Defaults
        AmdFeatureAction or AmdProfileCreateAction or AmdPropertyAction => null,
        IntelFeatureAction or IntelAppEntryAction or IntelPerAppSwitchAction => null,
        _ => throw Unsupported(a),
    };

    private bool ProfileExists(string profile) => _amdProfiles.IsAvailable && _amdProfiles.Profiles().Any(p => p.Name == profile);

    private AmdFeatureSnapshot CaptureAmd(AmdFeature feature)
    {
        if (!_amd.IsSupported(feature)) throw new TargetMissingException($"AMD {feature}");
        return new AmdFeatureSnapshot(AmdFeatures.Group(feature).Where(_amd.IsSupported).Select(_amd.Read).ToList());
    }

    /// <summary>
    /// Writes the group back, switched-off features first: turning a linked feature on can make the driver switch
    /// another off, so the ones that were on go last and win.
    /// </summary>
    private void RestoreAmd(AmdFeatureSnapshot s)
    {
        var supported = s.Group.Where(g => _amd.IsSupported(g.Feature)).ToList();
        if (supported.Count == 0) throw new TargetMissingException("AMD 3D settings");
        foreach (var g in supported.OrderBy(g => g.Values.TryGetValue("enabled", out var e) ? e : 0))
            if (_amd.Read(g.Feature) != g) _amd.Write(g);
    }

    /// <summary>The feature's info when it can be set at that scope (per-app needs IGCL's per-app support); else null.</summary>
    private IntelFeatureInfo? IntelInfo(IntelFeature f, string? app) =>
        _intel.IsAvailable && _intel.Supported().FirstOrDefault(i => i.Feature == f) is { } info && (app is null || info.PerApp) ? info : null;

    private IntelFeatureSnapshot CaptureIntel(IntelFeatureAction a)
    {
        var info = IntelInfo(a.Feature, a.App) ?? throw new TargetMissingException($"Intel {a.Feature}");
        var group = new List<IntelFeatureValue> { new(a.Feature, _intel.Read(a.Feature, a.App)) };
        foreach (var c in info.Conflicts.Distinct().Where(c => c != a.Feature && IntelInfo(c, a.App) is not null))
            group.Add(new(c, _intel.Read(c, a.App)));
        return new IntelFeatureSnapshot(a.App, group);
    }

    /// <summary>
    /// Writes the conflicting features back first and the changed feature last: the driver may switch a conflicting
    /// feature off while the changed one is still on, so the changed one has to be back at its old value at the end.
    /// </summary>
    private void RestoreIntel(IntelFeatureSnapshot s)
    {
        if (s.Group.Count == 0 || IntelInfo(s.Group[0].Feature, s.App) is null)
            throw new TargetMissingException($"Intel {(s.Group.Count > 0 ? s.Group[0].Feature.ToString() : "3D settings")}");
        foreach (var g in s.Group.Skip(1).Append(s.Group[0]))
            if (IntelInfo(g.Feature, s.App) is not null && _intel.Read(g.Feature, s.App) != g.Value) _intel.Write(g.Feature, s.App, g.Value);
    }

    private NvidiaSnapshot CaptureNvidia(string profile, uint id)
    {
        var (value, isSet) = _nvidia.Read(profile, id) ?? throw new TargetMissingException($"NVIDIA profile '{profile}'");
        return new NvidiaSnapshot(profile, id, isSet ? value : null);
    }

    private PowerSnapshot CapturePower(PowerSettingAction p)
    {
        var scheme = Scheme(p);
        var (ac, dc) = _power.Read(scheme, p.Subgroup, p.Setting) ?? throw new TargetMissingException($"power setting {p.Setting}");
        return new PowerSnapshot(scheme, p.Subgroup, p.Setting, ac, dc);
    }

    /// <summary>
    /// Undoing a "disable and stop" must bring an automatic service back now, not after the next restart,
    /// otherwise the feature stays broken while the app reports it as undone.
    /// </summary>
    private void SetAndStartIfAutomatic(string name, ServiceStart start)
    {
        _services.SetStartType(name, start);
        if (start is ServiceStart.Automatic or ServiceStart.AutomaticDelayed) _services.Start(name);
    }

    private void SetOrDelete(RegHive hive, string path, string name, RegistryValue? value)
    {
        if (value is null) registry.Delete(hive, path, name);
        else registry.Write(hive, path, name, value);
    }

    private static NotSupportedException Unsupported(TweakAction a) => new($"unsupported action {a.GetType().Name}");
}
