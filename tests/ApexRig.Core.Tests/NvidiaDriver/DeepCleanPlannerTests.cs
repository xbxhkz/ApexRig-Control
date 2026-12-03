using ApexRig.Core.NvidiaDriver.DeepClean;

namespace ApexRig.Core.Tests.NvidiaDriver;

public sealed class DeepCleanPlannerTests
{
    private const string Pf = @"C:\Program Files";
    private const string Pf86 = @"C:\Program Files (x86)";
    private const string Pd = @"C:\ProgramData";
    private const string NvSigner = "CN=NVIDIA Corporation, O=NVIDIA Corporation, L=Santa Clara, S=California, C=US";
    private const string MsSigner = "CN=Microsoft Windows Hardware Compatibility Publisher, O=Microsoft Corporation, L=Redmond, S=Washington, C=US";

    private static DeepCleanInventory Inventory(IReadOnlyList<string>? packages = null, IReadOnlyList<PnpDevice>? devices = null,
        IReadOnlyList<StoreDriver>? drivers = null, IReadOnlyList<string>? services = null, IReadOnlyList<UserProfile>? profiles = null) =>
        new(packages ?? [], devices ?? [], drivers ?? [], services ?? [], profiles ?? []);

    private static DeepCleanPlan Plan(DeepCleanInventory inv) => DeepCleanPlanner.Plan(inv, Pf, Pf86, Pd);

    [Fact]
    public void Only_nvidia_provider_and_signer_packages_are_removed()
    {
        var plan = Plan(Inventory(drivers:
        [
            new("oem12.inf", "NVIDIA", "Display", NvSigner),
            new("oem13.inf", "nvidia", "Media", NvSigner),
            new("oem14.inf", "NVIDIA", "USB", NvSigner),
            new("oem15.inf", "NVIDIA", "System", NvSigner),
            new("oem16.inf", "NVIDIA", "SoftwareComponent", NvSigner),
            new("oem17.inf", "NVIDIA", "SoftwareDevice", NvSigner),               // NVPCF
            new("oem20.inf", "NVIDIA", "Display", MsSigner),                      // NVIDIA provider, Microsoft signer
            new("oem21.inf", "NVIDIA", "Display", null),                          // no signer known
            new("oem22.inf", "Intel Corporation", "Display", "CN=Intel(R) pGFX, O=Intel Corporation, C=US"),
            new("display.inf", "Microsoft", "Display", MsSigner),                 // Windows' basic display
            new("display.inf", "NVIDIA", "Display", NvSigner),                    // not an OEM package name
            new("oem23.inf", "NVIDIA Corporation", "MEDIA", NvSigner),            // HD Audio's provider name
            new("oem30.inf", "NVIDIA Corp", "Display", NvSigner),                 // provider must be exactly one of the two
            new("oem31.inf", "NVIDIA Corporation", "Display", MsSigner),          // still needs NVIDIA's signer
            new("oem24.inf", "NVIDIA", "Net", NvSigner),                          // class not in the list
            new("oem25.inf", "NVIDIA", "Display", "CN=NVIDIA Corporation, O=Not NVIDIA Corporation, C=US"),
            new("oem26.inf", "NVIDIA", "Display", "CN=O=NVIDIA Corporation, O=Evil Corp, C=US"),
            new("oem27.inf", "NVIDIA", "Display", "NVIDIA Corporation"),           // a bare name is not a signer subject
            new("..\\oem28.inf", "NVIDIA", "Display", NvSigner),
            new("oem29.inf\n", "NVIDIA", "Display", NvSigner),                    // anchors must not allow a trailing newline
        ]));

        plan.Drivers.ShouldBe(["oem12.inf", "oem13.inf", "oem14.inf", "oem15.inf", "oem16.inf", "oem17.inf", "oem23.inf"]);
    }

    [Fact]
    public void Devices_limited_to_nvidia_functions()
    {
        var plan = Plan(Inventory(devices:
        [
            new(@"PCI\VEN_10DE&DEV_2684&SUBSYS_16F310DE&REV_A1\4&1A2B3C4D&0&0008", "Display"),
            new(@"HDAUDIO\FUNC_01&VEN_10DE&DEV_00A5&SUBSYS_10DE16F3&REV_1001\5&2B3C&0&0001", "Media"),
            new(@"PCI\VEN_10DE&DEV_22BA&SUBSYS_16F310DE&REV_A1\4&1A2B3C4D&0&0108", "USB"),
            new(@"ACPI\NVDA0820\NPCF", "System"),
            new(@"PCI\VEN_10DE&DEV_22E9\4&0", "System"),                              // System class only for ACPI\NVDA
            new(@"PCI\VEN_10DE&DEV_22BB\4&0", "Net"),                                 // NVIDIA, but not one of our classes
            new(@"PCI\VEN_8086&DEV_A780\3&11583659&0&10", "Display"),                // Intel iGPU
            new(@"ROOT\BasicDisplay\0000", "Display"),                               // Microsoft basic display
            new(@"USB\VID_046D&PID_C52B\5&1", "USB"),
            new(@"ROOT\ACPI\NVDA0820", "System"),                                    // ACPI\NVDA must be the start
            new(@"USB\VID_046D&PID_C52B\VEN_10DE", "USB"),                          // VEN_10DE only in the device-id part
            new(@"USB\VID_046D&PID_C52B\5&1&VEN_10DE", "USB"),
            new(@"PCI\VEN_10DEAD&DEV_1\4&0", "Display"),                            // must be a whole token
            new(@"PCI\DEV_1&XVEN_10DE\4&0", "Display"),
        ]));

        plan.Devices.ShouldBe(
        [
            @"PCI\VEN_10DE&DEV_2684&SUBSYS_16F310DE&REV_A1\4&1A2B3C4D&0&0008",
            @"HDAUDIO\FUNC_01&VEN_10DE&DEV_00A5&SUBSYS_10DE16F3&REV_1001\5&2B3C&0&0001",
            @"PCI\VEN_10DE&DEV_22BA&SUBSYS_16F310DE&REV_A1\4&1A2B3C4D&0&0108",
            @"ACPI\NVDA0820\NPCF",
        ]);
    }

    [Fact]
    public void Real_devices_from_this_pc()
    {
        // pnputil /enum-devices /connected on the owner's RTX 5080 laptop (2026-12-03, read-only).
        var plan = Plan(Inventory(devices:
        [
            new(@"PCI\VEN_10DE&DEV_22E9&SUBSYS_000010DE&REV_A1\4&f7d6044&0&0130", "System"),   // HD Audio controller on Microsoft's hdaudbus.inf
            new(@"HDAUDIO\FUNC_01&VEN_10DE&DEV_00AB&SUBSYS_10DE0000&REV_1001\5&1378237&0&0001", "MEDIA"),
            new(@"PCI\VEN_10DE&DEV_2C19&SUBSYS_14741462&REV_A1\03FE795B202DB04800", "Display"),
            new(@"ACPI\NVDA0820\NPCF", "SoftwareDevice"),
        ]));

        plan.Devices.ShouldBe(
        [
            @"HDAUDIO\FUNC_01&VEN_10DE&DEV_00AB&SUBSYS_10DE0000&REV_1001\5&1378237&0&0001",
            @"PCI\VEN_10DE&DEV_2C19&SUBSYS_14741462&REV_A1\03FE795B202DB04800",
            @"ACPI\NVDA0820\NPCF",
        ]);
    }

    [Fact]
    public void Real_driver_packages_from_this_pc()
    {
        // pnputil /enum-drivers on the same PC; signers as DriverStore reads them (embedded .sys signature).
        var plan = Plan(Inventory(drivers:
        [
            new("oem599.inf", "NVIDIA", "Display", NvSigner),               // nvmisi.inf
            new("oem89.inf", "NVIDIA Corporation", "MEDIA", NvSigner),      // nvhda.inf
            new("oem565.inf", "NVIDIA", "USB", NvSigner),                   // nvppc.inf
            new("oem638.inf", "NVIDIA", "SoftwareDevice", NvSigner),        // nvpcf.inf
            new("oem13.inf", "NVIDIA", "MEDIA", NvSigner),                  // nvvad.inf
            new("oem696.inf", "Intel Corporation", "Display", null),        // iigd_dch.inf
            new("oem712.inf", "Razer", "Display", null),
        ]));

        plan.Drivers.ShouldBe(["oem599.inf", "oem89.inf", "oem565.inf", "oem638.inf", "oem13.inf"]);
    }

    [Fact]
    public void Services_and_folders_from_allowlist_only()
    {
        var plan = Plan(Inventory(services: ["nvdisplay.containerlocalsystem", "NvContainerLocalSystem", "NvTelemetryContainer",
            "FvSvc", "NvFoo", "nvlddmkm", "Spooler"]));

        plan.Services.ShouldBe(["NVDisplay.ContainerLocalSystem", "NvContainerLocalSystem", "NvTelemetryContainer", "FvSvc"]);
        plan.Folders.ShouldBe(
        [
            @"C:\Program Files\NVIDIA Corporation",
            @"C:\Program Files (x86)\NVIDIA Corporation",
            @"C:\ProgramData\NVIDIA Corporation",
            @"C:\ProgramData\NVIDIA",
        ]);
        plan.RegistryKeys.ShouldBe([@"HKLM\SOFTWARE\NVIDIA Corporation", @"HKLM\SOFTWARE\WOW6432Node\NVIDIA Corporation"]);
    }

    [Fact]
    public void Per_user_folders_for_every_profile()
    {
        var plan = Plan(Inventory(profiles:
        [
            new("S-1-5-21-1004336348-1177238915-682003330-1001", @"C:\Users\Alex"),
            new("S-1-5-21-1004336348-1177238915-682003330-1002", @"D:\Profiles\Sam"),
            new("S-1-5-21-1-2-3-1003", "relative\\path"),                // not a full path: skipped
            new("not-a-sid", @"C:\Users\Odd"),                          // bad SID: folders kept, no hive key
            new("S-1-5-21-9-9-9-1004\n", @"\??\C:\Users\Nt"),           // trailing-newline SID, NT-prefixed path: both skipped
        ]));

        plan.Folders.ShouldBe(
        [
            @"C:\Program Files\NVIDIA Corporation",
            @"C:\Program Files (x86)\NVIDIA Corporation",
            @"C:\ProgramData\NVIDIA Corporation",
            @"C:\ProgramData\NVIDIA",
            @"C:\Users\Alex\AppData\Local\NVIDIA",
            @"C:\Users\Alex\AppData\Local\NVIDIA Corporation",
            @"D:\Profiles\Sam\AppData\Local\NVIDIA",
            @"D:\Profiles\Sam\AppData\Local\NVIDIA Corporation",
            @"C:\Users\Odd\AppData\Local\NVIDIA",
            @"C:\Users\Odd\AppData\Local\NVIDIA Corporation",
        ]);
        plan.RegistryKeys.ShouldBe(
        [
            @"HKLM\SOFTWARE\NVIDIA Corporation",
            @"HKLM\SOFTWARE\WOW6432Node\NVIDIA Corporation",
            @"HKU\S-1-5-21-1004336348-1177238915-682003330-1001\Software\NVIDIA Corporation",
            @"HKU\S-1-5-21-1004336348-1177238915-682003330-1002\Software\NVIDIA Corporation",
            @"HKU\S-1-5-21-1-2-3-1003\Software\NVIDIA Corporation",
        ]);
    }

    [Fact]
    public void Packages_are_nvidia_names_with_display_driver_last()
    {
        var plan = Plan(Inventory(packages: ["Display.Driver", "HDAudio.Driver", "Display.NView", "bad name; del", "HDAudio.Driver",
            ".", "..", "...", "PhysX\n"]));

        plan.Packages.ShouldBe(["HDAudio.Driver", "Display.NView", "Display.Driver"]);
    }
}
