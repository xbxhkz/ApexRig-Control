using ApexRig.Core.NvidiaDriver.DeepClean;
using ApexRig.Windows.NvidiaDriver.DeepClean;

namespace ApexRig.Integration;

/// <summary>
/// The deep clean's Windows side. Everything here is read-only: nothing is removed, deleted, registered or switched on
/// (no bcdedit set/deletevalue, no pnputil remove/delete, no manage-bde, no shutdown, no service changes).
/// </summary>
public sealed class DeepCleanPlatformTests
{
    private const string DriversXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <PnpUtil Version="10.0.26300" Command="/enum-drivers /format xml">
            <Driver DriverName="oem599.inf">
                <OriginalName>nvmisi.inf</OriginalName>
                <ProviderName>NVIDIA</ProviderName>
                <ClassName>Display</ClassName>
                <SignerName>Microsoft Windows Hardware Compatibility Publisher</SignerName>
            </Driver>
            <Driver DriverName="oem89.inf">
                <OriginalName>nvhda.inf</OriginalName>
                <ProviderName>NVIDIA Corporation</ProviderName>
                <ClassName>MEDIA</ClassName>
            </Driver>
        </PnpUtil>
        """;

    private const string DriversText = """
        Microsoft PnP Utility

        Published Name:     oem95.inf
        Original Name:      acerairplanemodecontroller.inf
        Provider Name:      Acer Incorporated
        Class Name:         HIDClass
        Driver Version:     06/02/2024 1.0.0.12

        Published Name:     oem599.inf
        Original Name:      nvmisi.inf
        Provider Name:      NVIDIA
        Class Name:         Display

        """;

    [Fact]
    public void Driver_store_xml_parses()
    {
        // Not gated: pure parsing.
        DriverStore.ParseXml(DriversXml).ShouldBe([
            new StoreDriver("oem599.inf", "NVIDIA", "Display", null), new StoreDriver("oem89.inf", "NVIDIA Corporation", "MEDIA", null)]);
        DriverStore.ParseXml(DriversText).ShouldBeNull();
        DriverStore.ParseXml("<?xml version=\"1.0\"?><!DOCTYPE PnpUtil [<!ENTITY e 'x'>]><PnpUtil/>").ShouldBeNull();   // DTDs refused
    }

    [Fact]
    public void Driver_store_text_parses()
    {
        DriverStore.ParseText(DriversText.Replace("\n", "\r\n")).ShouldBe([
            new StoreDriver("oem95.inf", "Acer Incorporated", "HIDClass", null), new StoreDriver("oem599.inf", "NVIDIA", "Display", null)]);
        DriverStore.ParseText("Nom publié :  oem1.inf").ShouldBeEmpty();   // localised labels: nothing found, nothing deleted
    }

    [Fact]
    public void Device_lists_parse()
    {
        const string xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <PnpUtil><Device InstanceId="ACPI\NVDA0820\NPCF"><ClassName>SoftwareDevice</ClassName></Device></PnpUtil>
            """;
        DeviceRemover.ParseXml(xml).ShouldBe([new PnpDevice(@"ACPI\NVDA0820\NPCF", "SoftwareDevice")]);
        DeviceRemover.ParseText("Instance ID:                PCI\\VEN_10DE&DEV_2C19\\03\nClass Name:                 Display\n")
            .ShouldBe([new PnpDevice(@"PCI\VEN_10DE&DEV_2C19\03", "Display")]);
    }

    [Fact]
    public void Service_command_line_quotes_both_paths()
    {
        DeepCleanService.BinaryPath(@"D:\Work\ApexRig-Control.exe", @"D:\Work\deep-clean.json")
            .ShouldBe("\"D:\\Work\\ApexRig-Control.exe\" --driver-deep-clean-service \"D:\\Work\\deep-clean.json\"");
        Should.Throw<ArgumentException>(() => DeepCleanService.BinaryPath(@"Work\a.exe", @"D:\s.json"));
        Should.Throw<ArgumentException>(() => DeepCleanService.BinaryPath(@"D:\a"".exe", @"D:\s.json"));
    }

    [Fact]
    public void Leftover_folders_are_allowlisted()
    {
        const string pf = @"C:\Program Files", x86 = @"C:\Program Files (x86)", pd = @"C:\ProgramData";
        NvidiaLeftovers.IsAllowedFolder(@"C:\Program Files\NVIDIA Corporation", pf, x86, pd).ShouldBeTrue();
        NvidiaLeftovers.IsAllowedFolder(@"C:\ProgramData\NVIDIA", pf, x86, pd).ShouldBeTrue();
        NvidiaLeftovers.IsAllowedFolder(@"C:\Users\a\AppData\Local\NVIDIA", pf, x86, pd).ShouldBeTrue();
        NvidiaLeftovers.IsAllowedFolder(@"C:\Program Files\NVIDIA", pf, x86, pd).ShouldBeFalse();
        NvidiaLeftovers.IsAllowedFolder(@"C:\Program Files\NVIDIA Corporation\..\..\Windows", pf, x86, pd).ShouldBeFalse();
        NvidiaLeftovers.IsAllowedFolder(@"C:\Windows", pf, x86, pd).ShouldBeFalse();
        NvidiaLeftovers.IsAllowedFolder(@"\\server\share\NVIDIA", pf, x86, pd).ShouldBeFalse();
    }

    [Fact]
    public void System_tools_resolve_under_system32()
    {
        SystemTools.Path("pnputil.exe").ShouldBe(Path.Combine(Environment.SystemDirectory, "pnputil.exe"));
    }

    [Fact]
    public void Driver_store_lists_nvidia_packages_with_signer()
    {
        Gate.Vm();
        var all = new DriverStore().List();   // read-only: pnputil /enum-drivers and signature checks
        all.Count.ShouldBeGreaterThan(10);
        var nvidia = all.Where(d => DriverStore.IsNvidiaProvider(d.Provider)).ToList();
        Assert.SkipWhen(nvidia.Count == 0, "No NVIDIA driver packages on this PC.");
        nvidia.ShouldAllBe(d => d.PublishedName.StartsWith("oem", StringComparison.OrdinalIgnoreCase));
        nvidia.ShouldContain(d => d.Signer != null && d.Signer.Contains("O=NVIDIA Corporation", StringComparison.OrdinalIgnoreCase));
        all.Where(d => !DriverStore.IsNvidiaProvider(d.Provider)).ShouldAllBe(d => d.Signer == null);
        DeviceRemover.List().ShouldNotBeEmpty();
    }

    [Fact]
    public void Bitlocker_status_reads()
    {
        Gate.VmAdmin();
        var drive = Path.GetPathRoot(Environment.SystemDirectory)![..2];
        var status = BitLockerSuspend.ProtectionStatus(drive);   // read-only WMI query
        if (status is not null) status.Value.ShouldBeLessThanOrEqualTo(2u);
        new BitLockerSuspend().IsProtected(drive).ShouldBe(status is { } s && s != 0);
    }

    [Fact]
    public void Pending_restart_reads()
    {
        Gate.Vm();
        var reasons = PendingRestart.Reasons();   // read-only registry reads
        new PendingRestart().IsPending().ShouldBe(reasons.Count > 0);
    }

    [Fact]
    public void Safe_mode_and_service_state_read()
    {
        Gate.VmAdmin();
        new SafeBoot().IsSafeMode.ShouldBeFalse();   // these tests never run in Safe Mode
        SafeBoot.IsSet().ShouldBeFalse();             // read-only: bcdedit /enum {current}
        DeepCleanService.IsRegistered().ShouldBeFalse();
    }
}
