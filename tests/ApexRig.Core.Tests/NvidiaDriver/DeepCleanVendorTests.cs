using ApexRig.Core.NvidiaDriver.DeepClean;

namespace ApexRig.Core.Tests.NvidiaDriver;

public sealed class DeepCleanVendorTests : IDisposable
{
    private const string Pf = @"C:\Program Files";
    private const string Pf86 = @"C:\Program Files (x86)";
    private const string Pd = @"C:\ProgramData";
    // .NET quotes RDN values that contain a comma (X500DistinguishedName.Name), as in AMD's real signer subject.
    private const string AmdSigner = "CN=\"Advanced Micro Devices, Inc.\", O=\"Advanced Micro Devices, Inc.\", L=Santa Clara, S=California, C=US";
    private const string NvSigner = "CN=NVIDIA Corporation, O=NVIDIA Corporation, L=Santa Clara, S=California, C=US";
    private const string MsSigner = "CN=Microsoft Windows Hardware Compatibility Publisher, O=Microsoft Corporation, L=Redmond, S=Washington, C=US";
    private readonly string _work = Path.Combine(Path.GetTempPath(), "apexrig-vendor-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_work)) Directory.Delete(_work, true);
    }

    [Fact]
    public void Nvidia_rule_equals_old_constants()
    {
        var v = DeepCleanVendor.Nvidia;
        v.Kind.ShouldBe(DeepCleanVendorKind.Nvidia);
        v.Providers.ShouldBe(["NVIDIA", "NVIDIA Corporation"]);
        v.Organization.ShouldBe("NVIDIA Corporation");
        v.VendorToken.ShouldBe("VEN_10DE");
        v.AcpiPrefix.ShouldBe(@"ACPI\NVDA");
        v.Services.ShouldBe(["NVDisplay.ContainerLocalSystem", "NvContainerLocalSystem", "NvTelemetryContainer", "FvSvc"]);
        v.DriverClasses.ShouldBe(["Display", "Media", "USB", "System", "SoftwareComponent", "SoftwareDevice"], ignoreOrder: true);
        v.DeviceClasses.ShouldBe(["Display", "Media", "USB", "System", "SoftwareDevice"], ignoreOrder: true);
        v.MachineKeys.ShouldBe([@"HKLM\SOFTWARE\NVIDIA Corporation", @"HKLM\SOFTWARE\WOW6432Node\NVIDIA Corporation"]);
        v.UserKey.ShouldBe(@"Software\NVIDIA Corporation");
        v.UserLocalFolders.ShouldBe(["NVIDIA", "NVIDIA Corporation"]);
        v.ProgramFolders.ShouldBe(["NVIDIA Corporation"]);
        v.ProgramDataFolders.ShouldBe(["NVIDIA Corporation", "NVIDIA"]);
        v.KernelService.ShouldBe("nvlddmkm");
    }

    [Fact]
    public void Default_plan_is_nvidia() =>
        DeepCleanPlanner.Plan(Inv(), Pf, Pf86, Pd).ShouldBeEquivalentTo(DeepCleanPlanner.Plan(Inv(), Pf, Pf86, Pd, DeepCleanVendor.Nvidia));

    private static DeepCleanInventory Inv(IReadOnlyList<PnpDevice>? devices = null, IReadOnlyList<StoreDriver>? drivers = null,
        IReadOnlyList<string>? services = null) =>
        new([], devices ?? [], drivers ?? [], services ?? [], [new UserProfile("S-1-5-21-1-2-3-1001", @"C:\Users\Sam")]);

    [Fact]
    public void Amd_plan_removes_only_amd_display()
    {
        var plan = DeepCleanPlanner.Plan(Inv(
            devices:
            [
                new(@"PCI\VEN_1002&DEV_7550&SUBSYS_24111002&REV_C0\4&2A1B3C&0&0008", "Display"),
                new(@"PCI\VEN_1002&DEV_AB30&SUBSYS_AB301002&REV_00\4&2A1B3C&0&0108", "MEDIA"),      // the card's HD Audio
                new(@"PCI\VEN_1022&DEV_14D8&SUBSYS_88771043&REV_00\3&11583659&0&00", "System"),     // Ryzen chipset (VEN_1022)
                new(@"PCI\VEN_10DE&DEV_2C58&SUBSYS_1\4&1", "Display"),
                new(@"ACPI\NVDA0820\NPCF", "SoftwareDevice"),
            ],
            drivers:
            [
                new("oem40.inf", "Advanced Micro Devices, Inc.", "Display", AmdSigner),
                new("oem41.inf", "AMD", "Display", AmdSigner),
                new("oem42.inf", "ATI Technologies Inc.", "Display", AmdSigner),
                new("oem43.inf", "Advanced Micro Devices, Inc.", "System", AmdSigner),          // chipset: never
                new("oem44.inf", "Advanced Micro Devices, Inc.", "MEDIA", AmdSigner),           // HD Audio: never
                new("oem45.inf", "NVIDIA", "Display", NvSigner),
            ],
            services: ["AMD External Events Utility", "amdfendr", "NVDisplay.ContainerLocalSystem", "AmdPPM"]),
            Pf, Pf86, Pd, DeepCleanVendor.Amd);

        plan.Devices.ShouldBe([@"PCI\VEN_1002&DEV_7550&SUBSYS_24111002&REV_C0\4&2A1B3C&0&0008"]);
        plan.Drivers.ShouldBe(["oem40.inf", "oem41.inf", "oem42.inf"]);
        plan.Services.ShouldBe(["AMD External Events Utility", "amdfendr"]);
        plan.Folders.ShouldAllBe(f => f.Contains(@"\AMD\"));
        plan.Folders.ShouldNotContain(@"C:\Program Files\AMD");          // shared with chipset software and Ryzen Master
        plan.Folders.ShouldNotContain(@"C:\ProgramData\AMD");
        plan.RegistryKeys.ShouldNotContain(@"HKLM\SOFTWARE\AMD");
        plan.RegistryKeys.ShouldContain(@"HKU\S-1-5-21-1-2-3-1001\" + DeepCleanVendor.Amd.UserKey);
    }

    [Fact]
    public void Amd_signer_must_be_amd()
    {
        DeepCleanPlanner.IsDriver(DeepCleanVendor.Amd, new("oem40.inf", "Advanced Micro Devices, Inc.", "Display", MsSigner)).ShouldBeFalse();
        DeepCleanPlanner.IsDriver(DeepCleanVendor.Amd, new("oem40.inf", "Advanced Micro Devices, Inc.", "Display", AmdSigner)).ShouldBeTrue();
        DeepCleanPlanner.IsDriver(DeepCleanVendor.Nvidia, new("oem40.inf", "Advanced Micro Devices, Inc.", "Display", AmdSigner)).ShouldBeFalse();
    }

    [Fact]
    public void Is_nvidia_driver_is_the_nvidia_rule()
    {
        var d = new StoreDriver("oem12.inf", "NVIDIA", "Display", NvSigner);
        DeepCleanPlanner.IsNvidiaDriver(d).ShouldBe(DeepCleanPlanner.IsDriver(DeepCleanVendor.Nvidia, d));
        DeepCleanPlanner.IsNvidiaDriver(d).ShouldBeTrue();
    }

    [Fact]
    public void State_without_vendor_reads_as_nvidia()
    {
        Directory.CreateDirectory(_work);
        var file = Path.Combine(_work, DeepCleanStateFile.FileName);
        var w = _work.Replace(@"\", @"\\");
        File.WriteAllText(file, $$"""
            {
              "Version": 1,
              "BatchId": "6f9619ff-8b86-d011-b42d-00cf4fc964ff",
              "ReleaseVersion": "621.47",
              "Keep": ["Display.Driver"],
              "WorkFolder": "{{w}}",
              "ExtractedPath": "{{w}}\\extracted",
              "StagedExe": "{{w}}\\ApexRig.exe",
              "Stage": "Staged",
              "BitLockerSuspended": false,
              "Message": null,
              "NotRemoved": [],
              "UpdatedAt": "2026-12-03T10:00:00+00:00"
            }
            """);
        var s = DeepCleanStateFile.Read(file, out var error);
        s.ShouldNotBeNull(error);
        s.Vendor.ShouldBe(DeepCleanVendorKind.Nvidia);
    }

    [Fact]
    public void State_round_trips_amd_vendor()
    {
        Directory.CreateDirectory(_work);
        var file = Path.Combine(_work, DeepCleanStateFile.FileName);
        var s = new DeepCleanState(1, Guid.NewGuid(), "25.11.1", [@"Packages\Drivers\Display\WT6A_INF\u0412345.inf"], _work,
            Path.Combine(_work, "extracted"), Path.Combine(_work, "ApexRig.exe"), DeepCleanStage.Staged, false, null, [],
            DateTimeOffset.UtcNow, DeepCleanVendorKind.Amd);
        DeepCleanStateFile.Write(file, s);
        File.ReadAllText(file).ShouldContain("\"Vendor\": \"Amd\"");
        DeepCleanStateFile.Read(file, out var error)!.Vendor.ShouldBe(DeepCleanVendorKind.Amd, error);
    }
}
