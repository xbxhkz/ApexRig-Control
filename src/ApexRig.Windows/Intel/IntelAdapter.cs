using System.Management;
using System.Text.RegularExpressions;
using ApexRig.Core.Platform;
using Microsoft.Win32;

namespace ApexRig.Windows.Intel;

/// <summary>
/// The present Intel display device's driver key: the device's own <c>Driver</c> pointer under
/// <c>HKLM\SYSTEM\CurrentControlSet\Enum\&lt;PNP id&gt;</c> names its display-class subkey. Never found by scanning
/// <c>MatchingDeviceId</c> — a PC that once had another Intel GPU keeps that GPU's stale key. Top-level values only.
/// </summary>
public sealed partial class IntelAdapter : IIntelAdapter
{
    public const string DisplayClassGuid = "{4d36e968-e325-11ce-bfc1-08002be10318}";
    public const string DisplayClassPath = @"SYSTEM\CurrentControlSet\Control\Class\" + DisplayClassGuid;
    private const string EnumPath = @"SYSTEM\CurrentControlSet\Enum";

    private readonly RegistryKey _root;

    [GeneratedRegex(@"^\{4d36e968-e325-11ce-bfc1-08002be10318\}\\(?<index>\d{4})$", RegexOptions.IgnoreCase)]
    private static partial Regex DisplayDriver();

    /// <summary><c>{4d36e968-…}\0003</c> → the HKLM-relative class key path; anything else (other class, traversal) → null.</summary>
    internal static string? ClassKeyFrom(string? driverProperty) =>
        driverProperty is not null && DisplayDriver().Match(driverProperty) is { Success: true } m
            ? DisplayClassPath + @"\" + m.Groups["index"].Value
            : null;

    /// <summary>PCI Intel display devices present now (Win32_VideoController), in WMI order.</summary>
    internal static IReadOnlyList<string> PresentPnpIds() =>
        [.. DisplayPnpIds().Where(id => id.StartsWith(@"PCI\VEN_8086", StringComparison.OrdinalIgnoreCase))];

    /// <summary>Every display adapter present now (Win32_VideoController), any vendor; empty when WMI fails.</summary>
    public static IReadOnlyList<string> DisplayPnpIds()
    {
        try
        {
            using var s = new ManagementObjectSearcher(@"root\cimv2", "SELECT PNPDeviceID FROM Win32_VideoController");
            using var results = s.Get();
            return [.. results.Cast<ManagementBaseObject>().Select(o => o["PNPDeviceID"] as string).OfType<string>()];
        }
        catch (Exception e) when (e is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <param name="isArc">Whether a PNP id is an Arc discrete GPU.</param>
    /// <param name="preferDiscrete">The GPU IGCL drives is discrete (true too when IGCL is unavailable), so the raw
    /// settings follow the same card as the Curated tab.</param>
    public static IntelAdapter Create(Func<string, bool> isArc, bool preferDiscrete) =>
        new(Registry.LocalMachine, Order(PresentPnpIds(), isArc, preferDiscrete), EnumPath, DisplayClassPath);

    /// <summary>The PNP ids with the preferred kind (Arc or integrated) first, otherwise in WMI order.</summary>
    internal static IReadOnlyList<string> Order(IReadOnlyList<string> pnpIds, Func<string, bool> isArc, bool preferDiscrete) =>
        [.. pnpIds.OrderBy(id => isArc(id) == preferDiscrete ? 0 : 1)];

    /// <param name="pnpIds">Present Intel display devices; the first whose driver key exists is used.</param>
    /// <param name="classPath">Tests point this at a fake tree; the path a device's Driver names is re-rooted onto it.</param>
    internal IntelAdapter(RegistryKey root, IEnumerable<string> pnpIds, string enumPath, string classPath)
    {
        _root = root;
        try
        {
            foreach (var id in pnpIds)
            {
                if (id.Contains("..", StringComparison.Ordinal)) continue;
                using var dev = root.OpenSubKey(enumPath + @"\" + id);
                if (ClassKeyFrom(dev?.GetValue("Driver") as string) is not { } real) continue;
                var path = classPath + real[DisplayClassPath.Length..];
                using var key = root.OpenSubKey(path);
                if (key is null) continue;
                ClassKeyPath = path;
                DeviceName = key.GetValue("DriverDesc") as string;
                return;
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
    }

    public bool IsPresent => ClassKeyPath is not null;
    public string? DeviceName { get; private set; }
    public string? ClassKeyPath { get; private set; }

    public IReadOnlyList<IntelRawValue> Values()
    {
        if (ClassKeyPath is null) return [];
        try
        {
            using var key = _root.OpenSubKey(ClassKeyPath);
            if (key is null) return [];
            return [.. key.GetValueNames().Where(n => n.Length > 0).Order(StringComparer.OrdinalIgnoreCase).Select(n =>
                new IntelRawValue(n, RegistryAccess.FromRaw(key.GetValueKind(n),
                    key.GetValue(n, null, RegistryValueOptions.DoNotExpandEnvironmentNames))))];
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return []; }
    }
}
