namespace ApexRig.Core.Cpu;

public enum CpuVendor { Unknown, Intel, Amd }

/// <summary>What ApexRig read about this PC's CPU at startup.</summary>
/// <param name="Name">The processor name Windows reports, e.g. "Intel(R) Core(TM) Ultra 9 275HX".</param>
/// <param name="Microcode">The loaded microcode revision; null when it couldn't be read.</param>
/// <param name="IsHybrid">The CPU has cores of more than one efficiency class (Intel performance + efficiency cores).</param>
/// <param name="AmdVcacheServiceInstalled">AMD's 3D V-Cache driver service is installed; null on non-AMD CPUs or when it
/// couldn't be read.</param>
public sealed record CpuFacts(CpuVendor Vendor, string Name, uint? Microcode, bool IsHybrid, bool? AmdVcacheServiceInstalled)
{
    public static CpuFacts Unknown { get; } = new(CpuVendor.Unknown, "", null, false, null);
}
