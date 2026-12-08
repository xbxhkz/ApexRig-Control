using ApexRig.Core.Cpu;
using ApexRig.Windows;
using Microsoft.Win32;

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

    /// <summary>Writing DefaultType creates Services\amd3dvcache\Preferences; that stub must not read as the driver.</summary>
    [Fact]
    public void Vcache_driver_needs_an_ImagePath_not_just_the_key()
    {
        var path = @"Software\ApexRigTest\vcache-" + Guid.NewGuid().ToString("N");
        try
        {
            using var svc = Registry.CurrentUser.CreateSubKey(path);
            svc.CreateSubKey("Preferences").Dispose();
            CpuInfo.VcacheDriverInstalled(svc).ShouldBeFalse();
            svc.SetValue("ImagePath", @"\SystemRoot\System32\drivers\amd3dvcache.sys", RegistryValueKind.ExpandString);
            CpuInfo.VcacheDriverInstalled(svc).ShouldBeTrue();
            CpuInfo.VcacheDriverInstalled(null).ShouldBeFalse();
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false); }
    }
}
