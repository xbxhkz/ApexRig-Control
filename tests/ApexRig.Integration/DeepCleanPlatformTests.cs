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

    private const string NvSigner = "CN=NVIDIA Corporation, O=NVIDIA Corporation, L=Santa Clara, S=California, C=US";
    private const string Pf = @"C:\Program Files", Pf86 = @"C:\Program Files (x86)", Pd = @"C:\ProgramData";
    private const string Alex = "S-1-5-21-1004336348-1177238915-682003330-1001";

    /// <summary>Records what NvidiaLeftovers would do; touches nothing.</summary>
    private sealed class FakeLeftovers : ILeftoverEffects
    {
        public List<string> Calls { get; } = [];
        public HashSet<string> LoadedHives { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool DisplayPackageLeft = true, DisplayServiceExists = true;
        public IReadOnlyList<UserProfile> Profiles() => [new(Alex, @"C:\Users\Alex")];
        public bool ServiceExists(string name) => name == NvidiaLeftovers.DisplayService ? DisplayServiceExists : true;
        public bool NoDisplayPackageLeft(DeepCleanVendor vendor) => !DisplayPackageLeft;
        public bool DeleteService(string name) { Calls.Add("service " + name); return true; }
        public IReadOnlyList<string> DeleteFolder(string folder) { Calls.Add("folder " + folder); return []; }
        public bool DeleteMachineKey(string path) { Calls.Add(@"key HKLM\" + path); return true; }

        public bool? DeleteUserKey(string sid, string path)
        {
            if (!LoadedHives.Contains(sid)) return null;
            Calls.Add($@"key HKU\{sid}\{path}");
            return true;
        }
    }

    private static DeepCleanPlan LeftoverPlan(IReadOnlyList<string>? services = null, IReadOnlyList<string>? folders = null,
        IReadOnlyList<string>? keys = null) => new([], [], [], services ?? [], folders ?? [], keys ?? []);

    [Fact]
    public void Leftover_folders_only_from_the_planners_own_list()
    {
        var fx = new FakeLeftovers();
        var left = NvidiaLeftovers.Remove(LeftoverPlan(folders:
        [
            @"C:\Program Files\NVIDIA Corporation", @"C:\ProgramData\NVIDIA", @"C:\Users\Alex\AppData\Local\NVIDIA",
            @"E:\AppData\Local\NVIDIA",                                   // looks like a profile folder, but no profile lives there
            @"C:\Users\Mallory\AppData\Local\NVIDIA Corporation",         // not a profile on this PC
            @"C:\Program Files\NVIDIA",
            @"C:\Program Files\NVIDIA Corporation\..\..\Windows",
        ]), fx, Pf, Pf86, Pd);

        fx.Calls.ShouldBe([@"folder C:\Program Files\NVIDIA Corporation", @"folder C:\ProgramData\NVIDIA", @"folder C:\Users\Alex\AppData\Local\NVIDIA"]);
        left.Count(l => l.Contains("not on the allowlist")).ShouldBe(4);
    }

    [Fact]
    public void Per_user_keys_left_when_the_hive_is_not_loaded_are_reported()
    {
        var fx = new FakeLeftovers();
        var key = $@"HKU\{Alex}\Software\NVIDIA Corporation";
        var left = NvidiaLeftovers.Remove(LeftoverPlan(keys: [@"HKLM\SOFTWARE\NVIDIA Corporation", key, @"HKLM\SOFTWARE\Microsoft"]),
            fx, Pf, Pf86, Pd);

        fx.Calls.ShouldBe([@"key HKLM\SOFTWARE\NVIDIA Corporation"]);
        left.ShouldContain(l => l.StartsWith(key, StringComparison.Ordinal) && l.Contains("wasn't signed in"));
        left.ShouldContain(l => l.StartsWith(@"HKLM\SOFTWARE\Microsoft", StringComparison.Ordinal) && l.Contains("not on the allowlist"));

        fx.LoadedHives.Add(Alex);
        fx.Calls.Clear();
        NvidiaLeftovers.Remove(LeftoverPlan(keys: [key]), fx, Pf, Pf86, Pd).ShouldBeEmpty();
        fx.Calls.ShouldBe([$@"key HKU\{Alex}\Software\NVIDIA Corporation"]);
    }

    [Fact]
    public void Display_service_key_only_once_no_nvidia_display_package_is_left()
    {
        var fx = new FakeLeftovers();
        NvidiaLeftovers.Remove(LeftoverPlan(services: ["NvContainerLocalSystem", "Spooler"]), fx, Pf, Pf86, Pd);
        fx.Calls.ShouldBe(["service NvContainerLocalSystem"]);

        fx.Calls.Clear();
        fx.DisplayPackageLeft = false;
        NvidiaLeftovers.Remove(LeftoverPlan(), fx, Pf, Pf86, Pd);
        fx.Calls.ShouldBe(["service nvlddmkm"]);
    }

    [Fact]
    public void Driver_delete_rechecks_the_package_just_before_deleting()
    {
        var runs = new List<string>();
        ToolResult Pnputil(string[] args) { runs.Add(string.Join(" ", args)); return new ToolResult(0, ""); }

        // oem5.inf now belongs to someone else (NVIDIA's uninstaller freed the number): never deleted.
        DriverStore.Delete("oem5.inf", () => [new StoreDriver("oem5.inf", "Intel Corporation", "Display", null)], _ => "CN=Intel, O=Intel Corporation",
            Pnputil).ShouldBeFalse();
        // Provider still NVIDIA, but no NVIDIA signer: never deleted.
        DriverStore.Delete("oem5.inf", () => [new StoreDriver("oem5.inf", "NVIDIA", "Display", null)], _ => null, Pnputil).ShouldBeFalse();
        runs.ShouldBeEmpty();
        // Already gone: nothing to run.
        DriverStore.Delete("oem5.inf", () => [], _ => NvSigner, Pnputil).ShouldBeTrue();
        runs.ShouldBeEmpty();
        // Still NVIDIA's: deleted.
        DriverStore.Delete("oem5.inf", () => [new StoreDriver("oem5.inf", "NVIDIA Corporation", "MEDIA", null)], _ => NvSigner, Pnputil).ShouldBeTrue();
        runs.ShouldBe(["/delete-driver oem5.inf /uninstall /force"]);
    }

    [Fact]
    public void Service_registration_needs_an_admin_only_work_folder_or_the_installed_exe()
    {
        bool Trusted(string dir) => dir.Equals(@"D:\Work\621.47", StringComparison.OrdinalIgnoreCase);
        const string installed = @"C:\Program Files\ApexRig-Control\ApexRig-Control.exe";

        DeepCleanService.TrustProblem(@"D:\Work\621.47\ApexRig-Control.exe", @"D:\Work\621.47\deep-clean.json", installed, Pf, Trusted)
            .ShouldBeNull();
        DeepCleanService.TrustProblem(installed, @"D:\Work\621.47\deep-clean.json", installed, Pf, Trusted).ShouldBeNull();
        DeepCleanService.TrustProblem(@"C:\Users\a\Downloads\ApexRig-Control.exe", @"D:\Work\621.47\deep-clean.json", installed, Pf, Trusted)
            .ShouldNotBeNull();                                                    // a user-writable exe never runs as LocalSystem
        DeepCleanService.TrustProblem(@"D:\Temp\ApexRig-Control.exe", @"D:\Temp\deep-clean.json", installed, Pf, Trusted)
            .ShouldNotBeNull();                                                    // the work folder isn't admin-only
        DeepCleanService.TrustProblem(@"D:\Tools\ApexRig-Control.exe", @"D:\Work\621.47\deep-clean.json", @"D:\Tools\ApexRig-Control.exe", Pf,
            Trusted).ShouldNotBeNull();                                            // "installed" only counts under Program Files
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
    public void User_key_delete_opens_the_hive_writable()
    {
        Gate.Vm();
        // Only a throwaway key under HKCU stands in for HKU (the real HKU is never touched by tests).
        var root = $@"Software\ApexRig-Test-{Guid.NewGuid():N}";
        using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"{root}\{Alex}\Software\NVIDIA Corporation\Global"))
            k.SetValue("x", 1);
        try
        {
            using var users = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(root)!;   // read-only, like Registry.Users
            WindowsLeftoverEffects.DeleteUserTree(users, Alex, @"Software\NVIDIA Corporation").ShouldBe(true);
            WindowsLeftoverEffects.DeleteUserTree(users, "S-1-5-21-9-9-9-9", @"Software\NVIDIA Corporation").ShouldBeNull();   // not loaded
            using var gone = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{root}\{Alex}\Software\NVIDIA Corporation");
            gone.ShouldBeNull();
        }
        finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false); }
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
