namespace ApexRig.Core.Catalog;

/// <summary>The only things a catalog entry can do. Each maps to a direct API call; none runs a process.</summary>
public abstract record TweakAction;

/// <summary>WindowsDefault null means the value is absent by default.</summary>
public sealed record RegistrySetAction(RegHive Hive, string Path, string Name, RegistryValue Value, RegistryValue? WindowsDefault) : TweakAction;

public sealed record RegistryDeleteAction(RegHive Hive, string Path, string Name, RegistryValue? WindowsDefault) : TweakAction;

public sealed record ServiceStartAction(string ServiceName, ServiceStart Target, ServiceStart WindowsDefault, bool StopNow) : TweakAction;

public sealed record ScheduledTaskAction(string TaskPath, bool Enabled, bool WindowsDefault) : TweakAction;
