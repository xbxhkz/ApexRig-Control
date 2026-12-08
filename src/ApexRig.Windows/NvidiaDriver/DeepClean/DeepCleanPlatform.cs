using System.ComponentModel;
using System.Runtime.InteropServices;
using ApexRig.Core.NvidiaDriver;
using ApexRig.Core.NvidiaDriver.DeepClean;
using Microsoft.Win32;

namespace ApexRig.Windows.NvidiaDriver.DeepClean;

/// <summary>The deep clean's Windows side: inventory, device and driver-store removal, leftovers, restart.</summary>
public sealed partial class DeepCleanPlatform(IDriverInstaller installer) : IDeepCleanPlatform
{
    public DeepCleanInventory Inventory(DeepCleanVendor vendor)
    {
        using var services = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
        // NVIDIA's own installer packages exist only for NVIDIA; AMD's software is removed with its driver packages.
        var packages = vendor.Kind == DeepCleanVendorKind.Nvidia ? installer.InstalledPackages() : [];
        return new DeepCleanInventory(packages, DeviceRemover.List(), new DriverStore().List(vendor),
            services?.GetSubKeyNames() ?? [], new WindowsLeftoverEffects().Profiles());
    }

    public bool RemoveDevice(string id) => DeviceRemover.Remove(id);

    public bool DeleteDriver(string oemInf, DeepCleanVendor vendor) => DriverStore.Delete(oemInf, vendor);

    public IReadOnlyList<string> RemoveLeftovers(DeepCleanPlan plan, DeepCleanVendor vendor) => NvidiaLeftovers.Remove(plan, vendor);

    public void Restart()
    {
        var r = SystemTools.Run("shutdown.exe", "/r", "/t", "0");
        if (r.ExitCode != 0) throw new InvalidOperationException($"Windows couldn't be restarted (exit code {r.ExitCode}): {r.Output.Trim()}");
    }

    public void DeleteOnReboot(string path)
    {
        if (!MoveFileEx(path, null, MoveFileDelayUntilReboot))
            throw new InvalidOperationException($"{path} couldn't be scheduled for removal: {new Win32Exception(Marshal.GetLastPInvokeError()).Message}");
    }

    private const uint MoveFileDelayUntilReboot = 0x4;

    [LibraryImport("kernel32.dll", EntryPoint = "MoveFileExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool MoveFileEx(string existing, string? replacement, uint flags);
}
