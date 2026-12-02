using ApexRig.Core.Platform;

namespace ApexRig.Core.Tests.Fakes;

public sealed class FakeDevices : IDeviceInventory
{
    public List<PciDevice> Devices { get; } = [];
    public bool Throw { get; set; }

    public IReadOnlyList<PciDevice> PresentPciDevices() =>
        Throw ? throw new InvalidOperationException("SetupAPI failed") : Devices.ToList();

    public static PciDevice Gpu(string id = @"PCI\VEN_10DE&DEV_2684&SUBSYS_00000000&REV_A1\4&1", int? max = 1) =>
        new(id, "NVIDIA GeForce RTX 4090", Guid.Parse("4d36e968-e325-11ce-bfc1-08002be10318"), 0x0300,
            InterruptSupport.LineBased | InterruptSupport.Msi, max, "PCI bus 1, device 0, function 0");

    public static PciDevice Nvme(string id = @"PCI\VEN_144D&DEV_A80A&SUBSYS_00000000&REV_00\4&2") =>
        new(id, "Samsung NVMe Controller", Guid.Parse("4d36e97b-e325-11ce-bfc1-08002be10318"), 0x0108,
            InterruptSupport.Msi | InterruptSupport.MsiX, 32, "PCI bus 2, device 0, function 0");

    public static PciDevice LegacyOnly(string id = @"PCI\VEN_8086&DEV_1234&SUBSYS_00000000&REV_00\3&3") =>
        new(id, "Legacy controller", Guid.Parse("4d36e97d-e325-11ce-bfc1-08002be10318"), 0x0C05,
            InterruptSupport.LineBased, null, null);
}
