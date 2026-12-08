using System.Management;
using ApexRig.Core.AmdDriver;
using ApexRig.Core.NvidiaDriver.DeepClean;
using ApexRig.Windows.NvidiaDriver.DeepClean;

namespace ApexRig.Windows.AmdDriver;

/// <summary>
/// AMD display packages in the driver store (the deep clean's AMD rule: AMD provider, Display class, AMD signer), each
/// with the hardware ids of the present devices using it (from Win32_PnPSignedDriver, which lists present devices only).
/// </summary>
public sealed class AmdDriverStore : IAmdDriverStore
{
    /// <exception cref="InvalidOperationException">pnputil couldn't list the store.</exception>
    public IReadOnlyList<(string OemInf, IReadOnlyList<string> BoundHardwareIds)> AmdDisplayPackages() =>
        Combine(new DriverStore().List(DeepCleanVendor.Amd), PresentDisplayBindings());

    /// <param name="bindings">Present display devices: PnP device id and the <c>oemNN.inf</c> they run on.</param>
    /// <remarks>An AMD device's id is shortened to its hardware id (<c>PCI\VEN_1002&amp;DEV_xxxx</c>); any other device keeps its
    /// full id, so it never matches an AMD card and its package is never taken as the card's alone.</remarks>
    public static IReadOnlyList<(string OemInf, IReadOnlyList<string> BoundHardwareIds)> Combine(IReadOnlyList<StoreDriver> store,
        IReadOnlyList<(string DeviceId, string InfName)> bindings) =>
        store.Where(d => DeepCleanPlanner.IsDriver(DeepCleanVendor.Amd, d))
            .Select(d => (d.PublishedName, (IReadOnlyList<string>)bindings
                .Where(b => b.InfName.Equals(d.PublishedName, StringComparison.OrdinalIgnoreCase))
                .Select(b => AmdCards.HardwareIdFrom(b.DeviceId) ?? b.DeviceId)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList()))
            .ToList();

    private static List<(string DeviceId, string InfName)> PresentDisplayBindings()
    {
        var result = new List<(string, string)>();
        try
        {
            using var s = new ManagementObjectSearcher(@"root\cimv2",
                "SELECT DeviceID, InfName FROM Win32_PnPSignedDriver WHERE DeviceClass = 'DISPLAY'");
            foreach (var o in s.Get().Cast<ManagementObject>())
                using (o)
                    if (o["DeviceID"] is string id && o["InfName"] is string inf && id.Length > 0 && inf.Length > 0) result.Add((id, inf));
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            // Bindings unknown: report them as unknown rather than "bound to nothing", so nothing is taken as the card's alone.
            throw new InvalidOperationException($"Windows couldn't list which driver each display device uses: {ex.Message}", ex);
        }
        return result;
    }
}
