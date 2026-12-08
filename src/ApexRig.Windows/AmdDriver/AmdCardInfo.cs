using System.Management;
using ApexRig.Core.AmdDriver;

namespace ApexRig.Windows.AmdDriver;

/// <summary>AMD display devices from Win32_VideoController (like the NVIDIA <c>GpuInfo</c>).</summary>
public sealed class AmdCardInfo : IAmdCardInfo
{
    public IReadOnlyList<AmdCard> All()
    {
        var result = new List<AmdCard>();
        try
        {
            using var s = new ManagementObjectSearcher(@"root\cimv2", "SELECT Name, DriverVersion, PNPDeviceID FROM Win32_VideoController");
            foreach (var o in s.Get().Cast<ManagementObject>())
                using (o)
                {
                    if (AmdCards.HardwareIdFrom(o["PNPDeviceID"] as string) is not { } id) continue;
                    var name = (o["Name"] as string)?.Trim() is { Length: > 0 } n ? n : "AMD graphics";
                    result.Add(new AmdCard(name, id, o["DriverVersion"] as string is { Length: > 0 } v ? v : null));
                }
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { }
        return result;
    }
}
