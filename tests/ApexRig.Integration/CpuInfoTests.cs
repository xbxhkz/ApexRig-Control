using ApexRig.Core.Cpu;
using ApexRig.Windows;

namespace ApexRig.Integration;

/// <summary>Reads this PC's CPU. Not gated: reading needs no admin and changes nothing.</summary>
public sealed class CpuInfoTests
{
    [Fact]
    public void Reads_this_pc()
    {
        var f = new CpuInfo().Facts;
        f.Vendor.ShouldNotBe(CpuVendor.Unknown);
        f.Name.ShouldNotBeNullOrWhiteSpace();
        f.Microcode.ShouldNotBeNull();
        if (f.Vendor == CpuVendor.Intel && f.Name.Contains("Core(TM) Ultra", StringComparison.Ordinal))
            f.IsHybrid.ShouldBeTrue();   // every Core Ultra has performance and efficiency cores
        if (f.Vendor == CpuVendor.Intel) f.AmdVcacheServiceInstalled.ShouldBeNull();
    }

    [Fact]
    public void Read_failure_gives_unknown() =>
        new CpuInfo(@"HARDWARE\DESCRIPTION\System\CentralProcessor\does-not-exist").Facts.ShouldBe(CpuFacts.Unknown);
}
