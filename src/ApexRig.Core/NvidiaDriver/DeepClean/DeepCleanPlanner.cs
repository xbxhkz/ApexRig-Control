using System.Text.RegularExpressions;

namespace ApexRig.Core.NvidiaDriver.DeepClean;

/// <summary>What a deep clean removes, in order. Registry keys are written <c>HKLM\…</c> / <c>HKU\&lt;sid&gt;\…</c>.</summary>
public sealed record DeepCleanPlan(IReadOnlyList<string> Packages, IReadOnlyList<string> Devices, IReadOnlyList<string> Drivers,
    IReadOnlyList<string> Services, IReadOnlyList<string> Folders, IReadOnlyList<string> RegistryKeys);

/// <summary>
/// Turns an inventory into a deep-clean plan. Only NVIDIA's own things are ever listed: driver packages need provider
/// <c>NVIDIA</c> or <c>NVIDIA Corporation</c> and an <c>O=NVIDIA Corporation</c> signer; services, folders and keys come
/// from fixed allowlists.
/// </summary>
public static partial class DeepCleanPlanner
{
    public const string NvidiaProvider = "NVIDIA";

    /// <summary>Provider names NVIDIA's packages use (HD Audio's <c>nvhda.inf</c> says "NVIDIA Corporation").</summary>
    public static readonly IReadOnlyList<string> NvidiaProviders = [NvidiaProvider, "NVIDIA Corporation"];
    public const string NvidiaOrganization = "NVIDIA Corporation";

    public static readonly IReadOnlyList<string> AllowedServices =
        ["NVDisplay.ContainerLocalSystem", "NvContainerLocalSystem", "NvTelemetryContainer", "FvSvc"];

    /// <summary>NVPCF is class SoftwareDevice on current drivers (System on older ones).</summary>
    private static readonly HashSet<string> DriverClasses = new(["Display", "Media", "USB", "System", "SoftwareComponent", "SoftwareDevice"],
        StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> DeviceClasses = new(["Display", "Media", "USB", "System", "SoftwareDevice"],
        StringComparer.OrdinalIgnoreCase);

    private static readonly string[] MachineKeys = [@"HKLM\SOFTWARE\NVIDIA Corporation", @"HKLM\SOFTWARE\WOW6432Node\NVIDIA Corporation"];
    private const string UserKey = @"Software\NVIDIA Corporation";
    private static readonly string[] UserLocalFolders = ["NVIDIA", "NVIDIA Corporation"];

    [GeneratedRegex(@"^oem[0-9]+\.inf\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OemInf();

    [GeneratedRegex(@"^S-1-[0-9]+(-[0-9]+)+\z", RegexOptions.CultureInvariant)]
    private static partial Regex Sid();

    [GeneratedRegex(@"^[A-Za-z0-9_.\-]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex PackageName();

    public static DeepCleanPlan Plan(DeepCleanInventory inv, string programFiles, string programFilesX86, string programData)
    {
        // Dependents first, the display driver itself last.
        var packages = inv.Packages.Where(p => p is not null && PackageName().IsMatch(p) && p.Trim('.').Length > 0)   // no "." / ".."
            .Distinct(StringComparer.Ordinal)
            .OrderBy(p => p.Equals(PackageComponents.DisplayDriver, StringComparison.Ordinal)).ToList();

        var devices = inv.Devices.Where(IsNvidiaDevice).Select(d => d.InstanceId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var drivers = inv.Drivers.Where(IsNvidiaDriver).Select(d => d.PublishedName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var present = inv.Services.Where(s => s is not null).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var services = AllowedServices.Where(present.Contains).ToList();

        var folders = new List<string>();
        void AddFolder(string? root, string name)
        {
            if (!DrivePath.TryFull(root, out var rootFull)) return;
            var full = Path.GetFullPath(Path.Combine(rootFull, name));
            if (!folders.Contains(full, StringComparer.OrdinalIgnoreCase)) folders.Add(full);
        }
        AddFolder(programFiles, "NVIDIA Corporation");
        AddFolder(programFilesX86, "NVIDIA Corporation");
        AddFolder(programData, "NVIDIA Corporation");
        AddFolder(programData, "NVIDIA");

        var keys = new List<string>(MachineKeys);
        foreach (var profile in inv.UserProfiles.Where(p => p is not null))
        {
            foreach (var name in UserLocalFolders) AddFolder(profile.ProfilePath, Path.Combine("AppData", "Local", name));
            if (profile.Sid is { } sid && Sid().IsMatch(sid))
            {
                var key = $@"HKU\{sid}\{UserKey}";
                if (!keys.Contains(key, StringComparer.OrdinalIgnoreCase)) keys.Add(key);
            }
        }

        return new DeepCleanPlan(packages, devices, drivers, services, folders, keys);
    }

    /// <remarks>System-class devices only as NVPCF (<c>ACPI\NVDA…</c>): the GPU's HD Audio controller is a System-class
    /// <c>VEN_10DE</c> device running Microsoft's <c>hdaudbus.inf</c>, which is never removed.</remarks>
    private static bool IsNvidiaDevice(PnpDevice? d) =>
        d is { InstanceId: { } id, Class: { } cls } && DeviceClasses.Contains(cls)
        && (id.StartsWith(@"ACPI\NVDA", StringComparison.OrdinalIgnoreCase)
            || (HasNvidiaVendorToken(id) && !cls.Equals("System", StringComparison.OrdinalIgnoreCase)));

    /// <summary><c>VEN_10DE</c> as a whole <c>&amp;</c>-separated token of the device-id part (between the first and
    /// second <c>\</c>), never in the instance suffix (e.g. a USB serial number).</summary>
    private static bool HasNvidiaVendorToken(string instanceId)
    {
        var parts = instanceId.Split('\\');
        return parts.Length >= 2
            && parts[1].Split('&').Any(t => t.Equals("VEN_10DE", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A driver-store package a deep clean may delete: <c>oemNN.inf</c>, NVIDIA provider, allowed class,
    /// <c>O=NVIDIA Corporation</c> signer. Checked again just before each delete.</summary>
    public static bool IsNvidiaDriver(StoreDriver? d) =>
        d is { PublishedName: { } name, Provider: { } provider, Class: { } cls }
        && OemInf().IsMatch(name)
        && NvidiaProviders.Contains(provider, StringComparer.OrdinalIgnoreCase)
        && DriverClasses.Contains(cls)
        && SignerOrganization(d.Signer) is { } org && org.Equals(NvidiaOrganization, StringComparison.OrdinalIgnoreCase);

    /// <summary>The <c>O=</c> value of an X.500 subject (quoted values allowed); null when absent or ambiguous.</summary>
    internal static string? SignerOrganization(string? subject)
    {
        if (string.IsNullOrWhiteSpace(subject)) return null;
        string? org = null;
        foreach (var part in SplitRdns(subject))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            if (!part[..eq].Trim().Equals("O", StringComparison.OrdinalIgnoreCase)) continue;
            if (org is not null) return null;   // two O= parts: refuse to guess
            var value = part[(eq + 1)..].Trim();
            if (value.Length >= 2 && value[0] == '"' && value[^1] == '"') value = value[1..^1].Replace("\"\"", "\"");
            org = value;
        }
        return org;
    }

    private static IEnumerable<string> SplitRdns(string subject)
    {
        var start = 0;
        var quoted = false;
        for (var i = 0; i < subject.Length; i++)
        {
            var c = subject[i];
            if (c == '"') quoted = !quoted;
            else if (c == '\\' && !quoted) i++;
            else if ((c == ',' || c == ';' || c == '+') && !quoted)
            {
                yield return subject[start..i];
                start = i + 1;
            }
        }
        yield return subject[start..];
    }
}
