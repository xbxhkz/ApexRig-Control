using ApexRig.Core.Catalog;
using ApexRig.Windows.Intel;
using Microsoft.Win32;

namespace ApexRig.Integration;

public sealed class IntelAdapterTests
{
    private const string Display = "{4d36e968-e325-11ce-bfc1-08002be10318}";

    [Theory]
    [InlineData(@"{4d36e968-e325-11ce-bfc1-08002be10318}\0003", @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0003")]
    [InlineData(@"{4D36E968-E325-11CE-BFC1-08002BE10318}\0012", @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0012")]
    [InlineData(@"{4d36e972-e325-11ce-bfc1-08002be10318}\0003", null)]   // network class
    [InlineData(@"{4d36e968-e325-11ce-bfc1-08002be10318}\..\0003", null)]
    [InlineData(@"{4d36e968-e325-11ce-bfc1-08002be10318}\03", null)]
    [InlineData(null, null)]
    public void Class_key_from_driver_property(string? driver, string? expected) =>
        IntelAdapter.ClassKeyFrom(driver).ShouldBe(expected);

    [Fact]
    public void Present_device_key_not_stale()
    {
        // Review Focus 2: a stale Intel key (0000, a GPU no longer present) comes first; the present device points at 0003.
        var root = @"Software\ApexRigTest\intel-" + Guid.NewGuid().ToString("N");
        var cls = root + @"\Class\" + Display;
        const string pnp = @"PCI\VEN_8086&DEV_7D67&SUBSYS_14741462&REV_06\3&11583659&0&10";
        try
        {
            using (var stale = Registry.CurrentUser.CreateSubKey(cls + @"\0000"))
            {
                stale.SetValue("MatchingDeviceId", @"PCI\VEN_8086&DEV_46A3&SUBSYS_159C1025");
                stale.SetValue("DriverDesc", "Intel(R) UHD Graphics");
                stale.SetValue("Stale", 1, RegistryValueKind.DWord);
            }
            using (var present = Registry.CurrentUser.CreateSubKey(cls + @"\0003"))
            {
                present.SetValue("MatchingDeviceId", @"PCI\VEN_8086&DEV_7D67&SUBSYS_14741462");
                present.SetValue("DriverDesc", "Intel(R) Graphics");
                present.SetValue("AdaptiveVsyncEnable", 1, RegistryValueKind.DWord);
                present.CreateSubKey("KMD").SetValue("Hidden", 1, RegistryValueKind.DWord);   // subkeys aren't shown
            }
            using (var dev = Registry.CurrentUser.CreateSubKey(root + @"\Enum\" + pnp))
                dev.SetValue("Driver", Display + @"\0003");

            var a = new IntelAdapter(Registry.CurrentUser, [pnp], root + @"\Enum", cls);
            a.IsPresent.ShouldBeTrue();
            a.DeviceName.ShouldBe("Intel(R) Graphics");
            a.ClassKeyPath.ShouldBe(cls + @"\0003");
            var values = a.Values().ToDictionary(v => v.Name, v => v.Value);
            values.Keys.ShouldNotContain("Stale");
            values.Keys.ShouldNotContain("Hidden");
            values["AdaptiveVsyncEnable"].ShouldBe(new RegistryValue(RegKind.DWord, 1u));
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false); }
    }

    [Fact]
    public void No_intel_gpu_is_not_present()
    {
        var a = new IntelAdapter(Registry.CurrentUser, [], @"Software\ApexRigTest\none\Enum", @"Software\ApexRigTest\none\Class");
        a.IsPresent.ShouldBeFalse();
        a.ClassKeyPath.ShouldBeNull();
        a.Values().ShouldBeEmpty();
    }

    [Fact]
    public void Present_device_key_on_this_pc()
    {
        Gate.Intel();
        var a = IntelAdapter.Create();
        a.IsPresent.ShouldBeTrue();
        using var key = Registry.LocalMachine.OpenSubKey(a.ClassKeyPath!);
        var matching = (key!.GetValue("MatchingDeviceId") as string)!;
        IntelAdapter.PresentPnpIds().ShouldContain(id => id.StartsWith(matching, StringComparison.OrdinalIgnoreCase));
        a.Values().ShouldNotBeEmpty();
    }
}
