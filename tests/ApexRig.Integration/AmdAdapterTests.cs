using ApexRig.Core.Catalog;
using ApexRig.Windows.Amd;
using Microsoft.Win32;

namespace ApexRig.Integration;

public sealed class AmdAdapterTests
{
    [Fact]
    public void Finds_the_amd_adapters_umd_key()
    {
        var root = @"Software\ApexRigTest\class-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var nv = Registry.CurrentUser.CreateSubKey(root + @"\0000"))
            {
                nv.SetValue("MatchingDeviceId", @"pci\ven_10de&dev_2c58");
                nv.CreateSubKey("UMD").Dispose();
            }
            using (var amd = Registry.CurrentUser.CreateSubKey(root + @"\0001"))
            {
                amd.SetValue("MatchingDeviceId", @"pci\ven_1002&dev_7550");
                amd.SetValue("DriverDesc", "AMD Radeon RX 9070 XT");
                using var umd = amd.CreateSubKey("UMD");
                umd.SetValue("TFQ", new byte[] { 0x32, 0x00 }, RegistryValueKind.Binary);
                umd.SetValue("Main3D_DEF", 3, RegistryValueKind.DWord);
            }
            Registry.CurrentUser.CreateSubKey(root + @"\Properties").Dispose();   // not an adapter

            var a = new AmdAdapter(Registry.CurrentUser, root);
            a.IsPresent.ShouldBeTrue();
            a.DeviceName.ShouldBe("AMD Radeon RX 9070 XT");
            a.UmdKeyPath.ShouldBe(root + @"\0001\UMD");
            var values = a.UmdValues().ToDictionary(v => v.Name, v => v.Value);
            values["TFQ"].ShouldBe(new RegistryValue(RegKind.Binary, new byte[] { 0x32, 0x00 }));
            values["Main3D_DEF"].ShouldBe(new RegistryValue(RegKind.DWord, 3u));
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false); }
    }

    [Fact]
    public void Prefers_the_adapter_adlx_picked_over_the_igpu()
    {
        var root = @"Software\ApexRigTest\class-" + Guid.NewGuid().ToString("N");
        try
        {
            foreach (var (sub, name) in new[] { ("0000", "AMD Radeon(TM) Graphics"), ("0001", "AMD Radeon RX 9070 XT") })
            {
                using var k = Registry.CurrentUser.CreateSubKey(root + @"\" + sub);
                k.SetValue("MatchingDeviceId", @"pci\ven_1002&dev_164e");
                k.SetValue("DriverDesc", name);
                k.CreateSubKey("UMD").Dispose();
            }
            new AmdAdapter(Registry.CurrentUser, root, " amd radeon rx 9070 xt ").UmdKeyPath.ShouldBe(root + @"\0001\UMD");
            new AmdAdapter(Registry.CurrentUser, root, "AMD Radeon RX 9070 XT").DeviceName.ShouldBe("AMD Radeon RX 9070 XT");
            new AmdAdapter(Registry.CurrentUser, root, "Some other name").UmdKeyPath.ShouldBe(root + @"\0000\UMD");   // no match: first
            new AmdAdapter(Registry.CurrentUser, root).UmdKeyPath.ShouldBe(root + @"\0000\UMD");
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false); }
    }

    [Fact]
    public void No_amd_gpu_is_not_present()
    {
        var a = AmdAdapter.Create();
        if (a.IsPresent) Assert.Skip("This PC has an AMD display adapter.");
        a.UmdKeyPath.ShouldBeNull();
        a.UmdValues().ShouldBeEmpty();
    }
}
