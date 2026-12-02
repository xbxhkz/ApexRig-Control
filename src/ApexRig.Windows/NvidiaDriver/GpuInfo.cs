using System.Management;
using ApexRig.Core.NvidiaDriver;

namespace ApexRig.Windows.NvidiaDriver;

/// <summary>The NVIDIA display adapter and its driver version, from Win32_VideoController.</summary>
public sealed class GpuInfo : IGpuInfo
{
    public NvidiaGpu? Find()
    {
        try
        {
            using var s = new ManagementObjectSearcher(@"root\cimv2", "SELECT Name, DriverVersion, PNPDeviceID FROM Win32_VideoController");
            foreach (var o in s.Get().Cast<ManagementObject>())
                using (o)
                {
                    if ((o["PNPDeviceID"] as string)?.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase) != true) continue;
                    if (o["Name"] is not string { Length: > 0 } name) continue;
                    return new NvidiaGpu(name.Trim(), NvidiaVersion.FromWindows(o["DriverVersion"] as string));
                }
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { }
        return null;
    }
}
