namespace ApexRig.Core.NvidiaDriver.DeepClean;

public enum DeepCleanVendorKind { Nvidia, Amd }

/// <summary>
/// What a deep clean may remove for one GPU vendor: provider and signer rules for driver-store packages, device classes,
/// and fixed allowlists of services, folders and registry keys. Nothing outside these lists is ever removed.
/// </summary>
/// <param name="Providers">Driver-store provider names (exact, case-insensitive).</param>
/// <param name="Organization">The signer's <c>O=</c> value packages must carry.</param>
/// <param name="VendorToken">PCI vendor token in device instance ids, e.g. <c>VEN_10DE</c>.</param>
/// <param name="AcpiPrefix">ACPI devices of this vendor in the allowed classes (NVIDIA's NVPCF), or null.</param>
/// <param name="KernelService">The display driver's own service, removed only once none of the vendor's display packages is left.</param>
public sealed record DeepCleanVendor(DeepCleanVendorKind Kind, string Name, IReadOnlyList<string> Providers, string Organization,
    string VendorToken, string? AcpiPrefix, IReadOnlyList<string> Services, IReadOnlySet<string> DriverClasses,
    IReadOnlySet<string> DeviceClasses, IReadOnlyList<string> MachineKeys, string UserKey, IReadOnlyList<string> UserLocalFolders,
    IReadOnlyList<string> ProgramFolders, IReadOnlyList<string> ProgramDataFolders, string? KernelService)
{
    private static HashSet<string> Set(params string[] items) => new(items, StringComparer.OrdinalIgnoreCase);

    /// <summary>NVIDIA: exactly the rule deep clean has used since Phase 8. NVPCF is class SoftwareDevice on current
    /// drivers (System on older ones); HD Audio's <c>nvhda.inf</c> uses the provider "NVIDIA Corporation".</summary>
    public static DeepCleanVendor Nvidia { get; } = new(DeepCleanVendorKind.Nvidia, "NVIDIA",
        ["NVIDIA", "NVIDIA Corporation"], "NVIDIA Corporation", "VEN_10DE", @"ACPI\NVDA",
        ["NVDisplay.ContainerLocalSystem", "NvContainerLocalSystem", "NvTelemetryContainer", "FvSvc"],
        Set("Display", "Media", "USB", "System", "SoftwareComponent", "SoftwareDevice"),
        Set("Display", "Media", "USB", "System", "SoftwareDevice"),
        [@"HKLM\SOFTWARE\NVIDIA Corporation", @"HKLM\SOFTWARE\WOW6432Node\NVIDIA Corporation"],
        @"Software\NVIDIA Corporation", ["NVIDIA", "NVIDIA Corporation"],
        ["NVIDIA Corporation"], ["NVIDIA Corporation", "NVIDIA"], "nvlddmkm");

    /// <summary>
    /// AMD Radeon. Display class only: Ryzen chipset, PSP, GPIO and HD Audio packages are AMD-signed too and are never
    /// touched. Folders and keys are Radeon Software's own (<c>CNext</c>, <c>CIM</c>, <c>CN</c>, shader caches), never
    /// the shared <c>AMD</c> roots that chipset software and Ryzen Master also use.
    /// </summary>
    public static DeepCleanVendor Amd { get; } = new(DeepCleanVendorKind.Amd, "AMD",
        ["Advanced Micro Devices, Inc.", "AMD", "ATI Technologies Inc."], "Advanced Micro Devices, Inc.", "VEN_1002", null,
        [
            "AMD External Events Utility",   // DDU AMD service list: Radeon display event service (atiesrxx.exe)
            "amdfendr",                      // DDU AMD list: Crash Defender filter driver (display only)
            "amdfendrmgr",                   // DDU AMD list: Crash Defender manager
            "AMD Crash Defender Service",    // AMD Cleanup Utility docs: Radeon Software's crash service
            "amdlog",                        // DDU AMD list: display driver logging service
        ],
        Set("Display"), Set("Display"),
        [@"HKLM\SOFTWARE\AMD\CN", @"HKLM\SOFTWARE\ATI Technologies", @"HKLM\SOFTWARE\WOW6432Node\AMD\CN",
         @"HKLM\SOFTWARE\WOW6432Node\ATI Technologies"],
        @"Software\AMD\CN",
        [@"AMD\DxCache", @"AMD\DxcCache", @"AMD\GLCache", @"AMD\VkCache", @"AMD\CN"],
        [@"AMD\CNext", @"AMD\CIM"], [@"AMD\CN"], "amdkmdag");

    public static DeepCleanVendor For(DeepCleanVendorKind kind) => kind == DeepCleanVendorKind.Amd ? Amd : Nvidia;
}
