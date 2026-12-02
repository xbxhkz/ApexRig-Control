namespace ApexRig.Core.Platform;

/// <summary>What a PCI device says it can do (DEVPKEY_PciDevice_InterruptSupport).</summary>
[Flags]
public enum InterruptSupport { None = 0, LineBased = 1, Msi = 2, MsiX = 4 }

/// <param name="PciClassCode">0xCCSS (base class, subclass) from the PCI\CC_xxxx compatible id, when present.</param>
/// <param name="MaxMessages">DEVPKEY_PciDevice_InterruptMessageMaximum, when reported.</param>
public sealed record PciDevice(string InstanceId, string Name, Guid ClassGuid, int? PciClassCode,
    InterruptSupport Support, int? MaxMessages, string? LocationInfo);

public interface IDeviceInventory
{
    /// <summary>Present PCI devices. A device that can't be read is left out; it never fails the list.</summary>
    IReadOnlyList<PciDevice> PresentPciDevices();
}
