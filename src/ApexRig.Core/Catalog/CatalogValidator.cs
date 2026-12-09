using System.Text.RegularExpressions;

namespace ApexRig.Core.Catalog;

public sealed record ValidationError(string TweakId, string Rule, string Message);

public static class KnownConditions
{
    public const string ActiveIsWifi = "network.activeIsWifi";
    public const string HasWifiAdapter = "hardware.hasWifiAdapter";
    public const string IsLaptop = "power.isLaptop";
    public const string OnBattery = "power.onBattery";
    public const string BitlockerOn = "security.bitlockerOn";
    public const string HypervisorPresent = "virtualization.hypervisorPresent";
    public const string NvidiaPresent = "gpu.nvidiaPresent";
    public const string AmdPresent = "gpu.amdPresent";
    public const string IntelPresent = "gpu.intelPresent";
    public const string CpuIntel = "cpu.intel";
    public const string CpuAmd = "cpu.amd";
    public const string CpuIntelHybrid = "cpu.intelHybrid";
    public const string CpuAmdDualCcdX3d = "cpu.amdDualCcdX3d";
    public const string CpuAmdVcacheDriver = "cpu.amdVcacheDriver";
    public const string CpuRaptorLakeDesktop = "cpu.raptorLakeDesktop";

    /// <summary>The conditions about the CPU, evaluated by <see cref="Cpu.CpuConditions"/>.</summary>
    public static IReadOnlySet<string> Cpu { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        CpuIntel, CpuAmd, CpuIntelHybrid, CpuAmdDualCcdX3d, CpuAmdVcacheDriver, CpuRaptorLakeDesktop,
    };

    public static IReadOnlySet<string> All { get; } = new HashSet<string>(
        [ActiveIsWifi, HasWifiAdapter, IsLaptop, OnBattery, BitlockerOn, HypervisorPresent, NvidiaPresent, AmdPresent, IntelPresent, .. Cpu], StringComparer.Ordinal);
}

public static partial class CatalogValidator
{
    [GeneratedRegex(@"^[a-z0-9]+(\.[a-z0-9-]+)+$")]
    private static partial Regex IdFormat();

    public static IReadOnlyList<ValidationError> Validate(TweakCatalog c, IReadOnlySet<string> knownConditions)
    {
        var errors = new List<ValidationError>();
        foreach (var t in c.Tweaks)
        {
            void Err(string rule, string msg) => errors.Add(new(t.Id, rule, msg));

            if (!IdFormat().IsMatch(t.Id))
                Err("id-format", $"id '{t.Id}' must be lowercase dot-separated segments");

            foreach (var (name, value) in new[] { ("title", t.Title), ("description", t.Description), ("implications", t.Implications) })
                if (string.IsNullOrWhiteSpace(value)) Err("text-required", $"{name} is required");

            if (t.Tier == Tier.Critical && string.IsNullOrWhiteSpace(t.Recovery))
                Err("critical-recovery", "critical tweaks must explain how to recover");

            if (t.Reversibility == Reversibility.NeedsInternet && t.Tier == Tier.Safe)
                Err("reversibility-tier", "tweaks that need internet to undo must be advanced or critical");

            foreach (var id in t.DependsOn.Concat(t.ConflictsWith))
            {
                if (id == t.Id) Err("self-reference", "a tweak cannot depend on or conflict with itself");
                else if (c.Find(id) is null) Err("dependency-exists", $"referenced tweak '{id}' does not exist");
            }

            foreach (var cond in t.Warnings.Select(w => w.When).Concat(t.AppliesTo.Requires))
                if (!knownConditions.Contains(cond)) Err("known-condition", $"unknown condition '{cond}'");

            if (t.Actions.Count == 0) Err("has-actions", "tweak has no actions");

            foreach (var a in t.Actions)
            {
                var noop = a switch
                {
                    RegistrySetAction r => r.WindowsDefault is not null && r.Value.Equals(r.WindowsDefault),
                    ServiceStartAction s => s.Target == s.WindowsDefault,
                    ScheduledTaskAction k => k.Enabled == k.WindowsDefault,
                    PowerSettingAction p => p.Ac == p.DefaultAc && p.Dc == p.DefaultDc,
                    _ => false,
                };
                if (noop) Err("default-differs", $"action {a} matches the Windows default, so it does nothing");
            }

            if (t.AppliesTo.MaxBuild < t.AppliesTo.MinBuild)
                Err("build-range", "maxBuild is lower than minBuild");
        }
        return errors;
    }
}
