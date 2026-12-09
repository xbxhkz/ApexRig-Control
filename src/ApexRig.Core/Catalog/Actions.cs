namespace ApexRig.Core.Catalog;

/// <summary>The only things a catalog entry can do. Each maps to a direct API call; none runs a process.</summary>
public abstract record TweakAction;

/// <summary>WindowsDefault null means the value is absent by default.</summary>
public sealed record RegistrySetAction(RegHive Hive, string Path, string Name, RegistryValue Value, RegistryValue? WindowsDefault) : TweakAction;

public sealed record RegistryDeleteAction(RegHive Hive, string Path, string Name, RegistryValue? WindowsDefault) : TweakAction;

public sealed record ServiceStartAction(string ServiceName, ServiceStart Target, ServiceStart WindowsDefault, bool StopNow) : TweakAction;

public sealed record ScheduledTaskAction(string TaskPath, bool Enabled, bool WindowsDefault) : TweakAction;

/// <summary>A power plan setting. Scheme null = whichever plan is active when the change is captured/applied.</summary>
public sealed record PowerSettingAction(Guid? Scheme, Guid Subgroup, Guid Setting, uint Ac, uint Dc, uint DefaultAc, uint DefaultDc) : TweakAction;

/// <summary>An NVIDIA driver profile setting (DWORD). The profile is addressed by name.</summary>
public sealed record NvidiaSettingAction(string Profile, uint SettingId, uint Value) : TweakAction;

/// <summary>Removes a profile's own value for an NVIDIA setting so the driver default applies.</summary>
public sealed record NvidiaUnsetAction(string Profile, uint SettingId) : TweakAction;

/// <summary>Sets one AMD (ADLX) feature system-wide. Capture snapshots the feature's whole linked group (<see cref="Platform.AmdFeatures.Group"/>).</summary>
public sealed record AmdFeatureAction(Platform.AmdFeatureState Target) : TweakAction;

/// <summary>Creates an AMD driver profile for a program (and assigns it) unless the profile already exists.</summary>
public sealed record AmdProfileCreateAction(string Exe, string Profile) : TweakAction;

/// <summary>Sets an AMD driver profile property; a null value removes it.</summary>
public sealed record AmdPropertyAction(string Profile, string Property, string? Value) : TweakAction;

/// <summary>Sets one Intel (IGCL) feature, system-wide (App null) or for one program. Capture also saves the features it conflicts with.</summary>
public sealed record IntelFeatureAction(Platform.IntelFeature Feature, string? App, int Value) : TweakAction;

/// <summary>Marks that ApexRig created a program's Intel settings entry, so revert can remove it (when IGCL allows).</summary>
public sealed record IntelAppEntryAction(string App) : TweakAction;

/// <summary>Turns on IGCL's global-or-per-app switch, which per-program values need on some drivers.</summary>
public sealed record IntelPerAppSwitchAction() : TweakAction;
