using System.Collections.Concurrent;
using System.Management;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using ApexRig.Core.Catalog;
using ApexRig.Core.Cpu;
using ApexRig.Core.Platform;
using ApexRig.Windows.Native;

namespace ApexRig.Windows;

/// <summary>
/// Evaluates the catalog's live conditions against this PC. Results are cached until <see cref="Reset"/>
/// so a full catalog refresh costs one WMI query per condition, not one per tweak.
/// </summary>
public sealed class LiveConditions : ILiveConditions
{
    private static readonly ushort[] PortableChassis = [8, 9, 10, 14, 30, 31, 32];
    private static readonly Lazy<CpuReference> EmbeddedCpuReference = new(CpuReferences.LoadEmbedded);
    private readonly ConcurrentDictionary<string, Lazy<bool>> _cache = new(StringComparer.Ordinal);
    private readonly ICpuInfo _cpu;
    private readonly CpuReference? _cpuReference;

    /// <summary>This PC, with the CPU read once per app run (<see cref="CpuInfo.Shared"/>).</summary>
    public LiveConditions() : this(CpuInfo.Shared, null) { }

    /// <param name="cpuReference">Null: the embedded catalog/cpu-reference.yaml.</param>
    public LiveConditions(ICpuInfo cpu, CpuReference? cpuReference)
    {
        _cpu = cpu;
        _cpuReference = cpuReference;
    }

    public void Reset() => _cache.Clear();

    public bool IsTrue(string conditionId)
    {
        if (!KnownConditions.All.Contains(conditionId))
            throw new ArgumentException($"Unknown condition '{conditionId}'.", nameof(conditionId));
        if (KnownConditions.Cpu.Contains(conditionId))
            return CpuConditions.Evaluate(conditionId, _cpu.Facts, _cpuReference ?? EmbeddedCpuReference.Value);
        return _cache.GetOrAdd(conditionId, id => new Lazy<bool>(() => Evaluate(id))).Value;
    }

    private static bool Evaluate(string id)
    {
        try
        {
            return id switch
            {
                KnownConditions.ActiveIsWifi => WifiInterfaces().Any(n =>
                    n.OperationalStatus == OperationalStatus.Up &&
                    n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork
                                                                  && !g.Address.Equals(System.Net.IPAddress.Any))),
                KnownConditions.HasWifiAdapter => WifiInterfaces().Any(),
                KnownConditions.IsLaptop =>
                    Wmi(@"root\cimv2", "SELECT ChassisTypes FROM Win32_SystemEnclosure")
                        .Any(o => o["ChassisTypes"] is ushort[] t && t.Any(PortableChassis.Contains))
                    || Wmi(@"root\cimv2", "SELECT DeviceID FROM Win32_Battery").Any(),
                KnownConditions.OnBattery => Kernel32.GetSystemPowerStatus(out var ps) && ps.ACLineStatus == 0,
                KnownConditions.BitlockerOn =>
                    Wmi(@"root\cimv2\Security\MicrosoftVolumeEncryption",
                            $"SELECT ProtectionStatus FROM Win32_EncryptableVolume WHERE DriveLetter = '{SystemDrive()}'")
                        .Any(o => o["ProtectionStatus"] is uint s && s == 1),
                KnownConditions.HypervisorPresent =>
                    Wmi(@"root\cimv2", "SELECT HypervisorPresent FROM Win32_ComputerSystem")
                        .Any(o => o["HypervisorPresent"] is true),
                KnownConditions.NvidiaPresent => VideoControllerFrom("VEN_10DE"),
                KnownConditions.AmdPresent => VideoControllerFrom("VEN_1002"),
                KnownConditions.IntelPresent => VideoControllerFrom("VEN_8086"),
                _ => false,
            };
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or NetworkInformationException
                                       or System.Runtime.InteropServices.COMException)
        {
            // A condition we cannot read is treated as false; warnings still show the tweak's static "breaks" list.
            return false;
        }
    }

    private static IEnumerable<NetworkInterface> WifiInterfaces() =>
        NetworkInterface.GetAllNetworkInterfaces().Where(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211);

    private static string SystemDrive() => Environment.GetEnvironmentVariable("SystemDrive") ?? "C:";

    /// <summary>A display adapter whose PNP device id names this PCI vendor (VEN_10DE NVIDIA, VEN_1002 AMD).</summary>
    private static bool VideoControllerFrom(string vendor) =>
        Wmi(@"root\cimv2", "SELECT PNPDeviceID FROM Win32_VideoController")
            .Any(o => (o["PNPDeviceID"] as string)?.Contains(vendor, StringComparison.OrdinalIgnoreCase) == true);

    private static List<ManagementBaseObject> Wmi(string scope, string query)
    {
        using var searcher = new ManagementObjectSearcher(scope, query);
        return searcher.Get().Cast<ManagementBaseObject>().ToList();
    }
}
