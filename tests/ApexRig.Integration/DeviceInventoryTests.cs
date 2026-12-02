using ApexRig.Core.Platform;
using ApexRig.Windows;

namespace ApexRig.Integration;

public class DeviceInventoryTests
{
    [Fact]
    public void Lists_present_pci_devices_with_names()
    {
        Gate.Vm();
        var devices = new DeviceInventory().PresentPciDevices();
        devices.ShouldNotBeEmpty();
        devices.ShouldAllBe(d => !string.IsNullOrWhiteSpace(d.Name));
        devices.Select(d => d.InstanceId).ShouldBeUnique();
    }

    [Fact]
    public void Instance_ids_start_with_PCI()
    {
        Gate.Vm();
        new DeviceInventory().PresentPciDevices().ShouldAllBe(d => d.InstanceId.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void At_least_one_device_reports_msi_support()
    {
        Gate.Vm();
        var devices = new DeviceInventory().PresentPciDevices();
        devices.ShouldContain(d => (d.Support & (InterruptSupport.Msi | InterruptSupport.MsiX)) != 0);
        devices.ShouldContain(d => d.PciClassCode != null);
    }
}
