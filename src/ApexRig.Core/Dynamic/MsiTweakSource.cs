using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using ApexRig.Core.Catalog;
using ApexRig.Core.Platform;

namespace ApexRig.Core.Dynamic;

public enum MsiMode { On, Off }
public enum InterruptPriority : uint { Undefined = 0, Low = 1, Normal = 2, High = 3 }

/// <summary>
/// Turns the MSI mode and interrupt priority changes the user asked for on the Interrupts page into ordinary
/// registry tweaks under the device's Enum key. Only present devices with a validated instance id get tweaks.
/// </summary>
public sealed partial class MsiTweakSource(IDeviceInventory devices, IReadOnlyList<MsiClassRef> reference) : IDynamicTweakSource
{
    public const string Category = "Interrupts (MSI)";
    private const string EnumRoot = @"SYSTEM\CurrentControlSet\Enum\";
    private const string MsiKey = @"\Device Parameters\Interrupt Management\MessageSignaledInterruptProperties";
    private const string AffinityKey = @"\Device Parameters\Interrupt Management\Affinity Policy";

    // \z, not $: in .NET "$" also matches before a trailing newline.
    [GeneratedRegex(@"^[A-Za-z0-9_&.\-\\{}#]+\z")]
    private static partial Regex SafeId();

    private readonly Dictionary<string, MsiMode> _modes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, InterruptPriority> _priorities = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _gate = new();

    public IReadOnlyList<MsiClassRef> Reference => reference;

    /// <summary>Instance ids become registry path segments, so only a conservative character set is accepted.</summary>
    public static bool IsSafeInstanceId(string id) => SafeId().IsMatch(id) && !id.Contains("..", StringComparison.Ordinal);

    /// <summary>Short, stable, case-insensitive id fragment: first 10 hex chars of SHA-256 of the upper-cased instance id.</summary>
    public static string DeviceKey(string instanceId) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(instanceId.ToUpperInvariant())))[..10];

    /// <summary>HKLM-relative key holding MSISupported for a (validated) instance id.</summary>
    public static string MsiPath(string instanceId) => EnumRoot + instanceId + MsiKey;

    /// <summary>HKLM-relative key holding DevicePriority for a (validated) instance id.</summary>
    public static string AffinityPath(string instanceId) => EnumRoot + instanceId + AffinityKey;

    public const string MsiValueName = "MSISupported";
    public const string PriorityValueName = "DevicePriority";

    public static string ModeId(string instanceId) => $"msi.{DeviceKey(instanceId)}.mode";
    public static string PriorityId(string instanceId) => $"msi.{DeviceKey(instanceId)}.priority";

    /// <exception cref="ArgumentException">the instance id is not safe to use in a registry path.</exception>
    public void RequestMode(string instanceId, MsiMode mode)
    {
        Check(instanceId);
        lock (_gate) _modes[instanceId] = mode;
    }

    /// <exception cref="ArgumentException">the instance id is not safe to use in a registry path.</exception>
    public void RequestPriority(string instanceId, InterruptPriority priority)
    {
        Check(instanceId);
        if (!Enum.IsDefined(priority)) throw new ArgumentOutOfRangeException(nameof(priority));
        lock (_gate) _priorities[instanceId] = priority;
    }

    public IReadOnlyList<TweakDefinition> Generate()
    {
        Dictionary<string, MsiMode> modes;
        Dictionary<string, InterruptPriority> priorities;
        lock (_gate)
        {
            if (_modes.Count == 0 && _priorities.Count == 0) return [];
            modes = new(_modes, StringComparer.OrdinalIgnoreCase);
            priorities = new(_priorities, StringComparer.OrdinalIgnoreCase);
        }

        var result = new List<TweakDefinition>();
        foreach (var d in devices.PresentPciDevices())
        {
            if (!IsSafeInstanceId(d.InstanceId)) continue;
            var cls = MsiReference.Classify(d, reference);
            if (modes.TryGetValue(d.InstanceId, out var mode)) result.Add(BuildMode(d, cls, mode));
            if (priorities.TryGetValue(d.InstanceId, out var prio)) result.Add(BuildPriority(d, cls, prio));
        }
        return result;
    }

    private static TweakDefinition BuildMode(PciDevice d, MsiClassRef cls, MsiMode mode)
    {
        List<BreakItem> breaks = [new("Device may stop working until reverted",
            $"If {d.Name} doesn't support {(mode == MsiMode.On ? "MSI" : "line-based interrupts")} properly, it stops working after the restart.")];
        if (cls.Tier == Tier.Critical)
            breaks.Add(new("Windows may not start", "This device is a storage controller; if it stops working Windows can't load."));

        return Build(ModeId(d.InstanceId), $"{d.Name}: MSI {(mode == MsiMode.On ? "on" : "off")}", d, cls,
            $"Switches {d.Name} to {(mode == MsiMode.On ? "message-signaled interrupts (MSI)" : "line-based interrupts")}. {cls.Notes}",
            breaks,
            new RegistrySetAction(RegHive.Machine, MsiPath(d.InstanceId), MsiValueName,
                new RegistryValue(RegKind.DWord, mode == MsiMode.On ? 1u : 0u), null));
    }

    private static TweakDefinition BuildPriority(PciDevice d, MsiClassRef cls, InterruptPriority p) =>
        Build(PriorityId(d.InstanceId), $"{d.Name}: interrupt priority {p}", d, cls,
            $"Sets the interrupt priority Windows gives {d.Name} to {p}. Higher priority can reduce latency for this device " +
            "at the expense of others; the effect is often small and depends on the platform.",
            [new("Device may stop working until reverted", $"Some drivers misbehave with a non-default priority; revert if {d.Name} acts up.")],
            new RegistrySetAction(RegHive.Machine, AffinityPath(d.InstanceId), PriorityValueName,
                new RegistryValue(RegKind.DWord, (uint)p), null));

    private static TweakDefinition Build(string id, string title, PciDevice d, MsiClassRef cls, string description,
        IReadOnlyList<BreakItem> breaks, TweakAction action) => new(
        Id: id, Title: title, Category: Category, Subcategory: cls.Title, Tags: ["msi", "interrupts", cls.Key],
        Tier: cls.Tier, Evidence: Evidence.Reported, Reversibility: Reversibility.Exact, Restart: RestartKind.Reboot,
        Description: description,
        Implications: $"Takes effect after a restart. Usual default for this kind of device: {cls.UsualDefault}. " +
                      "Updating or re-installing the driver can reset this.",
        Breaks: breaks, DependsOn: [], ConflictsWith: [], Affects: [d.InstanceId],
        AppliesTo: new AppliesTo(AppliesTo.DefaultMinBuild, null, null, []), Recovery: cls.Recovery,
        Warnings: [], Actions: [action]);

    private static void Check(string instanceId)
    {
        if (!IsSafeInstanceId(instanceId))
            throw new ArgumentException("Unsupported device id: it contains characters ApexRig won't put in a registry path.", nameof(instanceId));
    }
}
