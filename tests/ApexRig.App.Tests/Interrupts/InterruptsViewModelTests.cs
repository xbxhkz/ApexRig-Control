using ApexRig.App.Interrupts;
using ApexRig.Core.Catalog;
using ApexRig.Core.Dynamic;
using ApexRig.Core.Engine;
using ApexRig.Core.Platform;
using ApexRig.Core.Tests.Fakes;

namespace ApexRig.App.Tests.Interrupts;

public sealed class InterruptsViewModelTests : IDisposable
{
    private static readonly IReadOnlyList<MsiClassRef> Refs = MsiReference.LoadEmbedded();
    private const string GpuId = @"PCI\VEN_10DE&DEV_2684&SUBSYS_16F110DE&REV_A1\4&2B2D3D51&0&0008";

    private readonly FakeDevices _devices = new();
    private readonly MsiTweakSource _source;
    private readonly TestWorld _w;

    public InterruptsViewModelTests()
    {
        _devices.Devices.AddRange([
            FakeDevices.LegacyOnly(),
            FakeDevices.Nvme(),
            new PciDevice(@"PCI\VEN_8086&DEV_15F3\1&1", "Intel Ethernet", Guid.Empty, 0x0200, InterruptSupport.MsiX, 16, null),
            new PciDevice(@"PCI\VEN_8086&DEV_7AD0\1&2", "High Definition Audio", Guid.Empty, 0x0403, InterruptSupport.Msi, 1, null),
            new PciDevice(@"PCI\VEN_8086&DEV_7AE0\1&3", "USB 3.2 eXtensible Host Controller", Guid.Empty, 0x0C03, InterruptSupport.Msi, 8, null),
            FakeDevices.Gpu(GpuId),
        ]);
        _source = new MsiTweakSource(_devices, Refs);
        _w = new TestWorld([_source]);
    }

    private InterruptsViewModel Vm() => new(_w.State, _devices, _w.Reg, _source, _w.Set, _w.Settings, Refs);
    private void Advanced() => _w.Settings.Update(s => s with { AdvancedMode = true });
    private static DeviceRow Row(InterruptsViewModel vm, string name) => vm.Devices.Single(d => d.Device.Name == name);

    [Fact]
    public void Devices_sorted_by_class_group()
    {
        Vm().Devices.Select(d => d.Class.Key).ShouldBe(["gpu", "network", "audio", "usb-xhci", "nvme", "other"]);
    }

    [Fact]
    public void Support_text_describes_capabilities()
    {
        var vm = Vm();
        Row(vm, "Intel Ethernet").SupportText.ShouldBe("MSI-X, up to 16 messages");
        Row(vm, "NVIDIA GeForce RTX 4090").SupportText.ShouldBe("MSI, up to 1 message");
        Row(vm, "Legacy controller").SupportText.ShouldBe("Line-based only");
    }

    [Fact]
    public void Read_only_without_advanced_mode()
    {
        var vm = Vm();
        vm.CanEdit.ShouldBeFalse();
        var gpu = Row(vm, "NVIDIA GeForce RTX 4090");
        vm.StageMsiOnCommand.CanExecute(gpu).ShouldBeFalse();
        vm.StageMsiOnCommand.Execute(gpu);
        _w.Set.Items.ShouldBeEmpty();

        Advanced();
        vm.CanEdit.ShouldBeTrue();
        vm.StageMsiOnCommand.CanExecute(gpu).ShouldBeTrue();
    }

    [Fact]
    public void Stage_on_adds_msi_tweak_to_pending()
    {
        Advanced();
        var vm = Vm();
        vm.StageMsiOnCommand.Execute(Row(vm, "NVIDIA GeForce RTX 4090"));

        var id = MsiTweakSource.ModeId(GpuId);
        _w.Set.Items.ShouldContainKey(id);
        _w.Set.Items[id].ShouldBe(ChangeKind.Apply);
        _w.State.Catalog.Find(id)!.Title.ShouldBe("NVIDIA GeForce RTX 4090: MSI on");
    }

    [Fact]
    public void Stage_off_and_priority()
    {
        Advanced();
        var vm = Vm();
        var gpu = Row(vm, "NVIDIA GeForce RTX 4090");
        vm.StageMsiOffCommand.Execute(gpu);
        vm.StagePriorityCommand.Execute((gpu, InterruptPriority.High));

        _w.State.Catalog.Find(MsiTweakSource.ModeId(GpuId))!.Title.ShouldEndWith("MSI off");
        _w.Set.Items.Keys.ShouldBe([MsiTweakSource.ModeId(GpuId), MsiTweakSource.PriorityId(GpuId)], ignoreOrder: true);
    }

    [Fact]
    public void Staging_what_is_already_configured_does_not_add_to_pending()
    {
        _w.Reg.Seed(RegHive.Machine, MsiTweakSource.MsiPath(GpuId), "MSISupported", new RegistryValue(RegKind.DWord, 1u));
        Advanced();
        var vm = Vm();
        vm.StageMsiOnCommand.Execute(Row(vm, "NVIDIA GeForce RTX 4090"));
        _w.Set.Items.ShouldBeEmpty();
        vm.Warning.ShouldNotBeNull();
    }

    [Fact]
    public void Unsupported_id_row_cannot_stage()
    {
        _devices.Devices.Add(FakeDevices.Gpu(@"PCI\VEN_1\..\..\SOFTWARE", max: 1) with { Name = "Odd device" });
        Advanced();
        var vm = Vm();
        var odd = Row(vm, "Odd device");
        odd.IdSupported.ShouldBeFalse();
        odd.ConfiguredMsi.ShouldBe("Unsupported device id");
        vm.StageMsiOnCommand.CanExecute(odd).ShouldBeFalse();
        vm.StagePriorityCommand.CanExecute((odd, InterruptPriority.High)).ShouldBeFalse();
        vm.StageMsiOnCommand.Execute(odd);
        _w.Set.Items.ShouldBeEmpty();
    }

    [Fact]
    public void Configured_value_reads_driver_default_when_absent()
    {
        _w.Reg.Seed(RegHive.Machine, MsiTweakSource.MsiPath(FakeDevices.Nvme().InstanceId), "MSISupported", new RegistryValue(RegKind.DWord, 0u));
        _w.Reg.Seed(RegHive.Machine, MsiTweakSource.AffinityPath(FakeDevices.Nvme().InstanceId), "DevicePriority", new RegistryValue(RegKind.DWord, 3u));
        var vm = Vm();
        Row(vm, "NVIDIA GeForce RTX 4090").ConfiguredMsi.ShouldBe("Driver default");
        Row(vm, "NVIDIA GeForce RTX 4090").Priority.ShouldBe(InterruptPriority.Undefined);
        Row(vm, "Samsung NVMe Controller").ConfiguredMsi.ShouldBe("Off");
        Row(vm, "Samsung NVMe Controller").Priority.ShouldBe(InterruptPriority.High);
    }

    [Fact]
    public void Refresh_rereads_devices_and_removes_pending_for_vanished_devices()
    {
        Advanced();
        var vm = Vm();
        vm.StageMsiOnCommand.Execute(Row(vm, "NVIDIA GeForce RTX 4090"));
        _devices.Devices.RemoveAll(d => d.InstanceId == GpuId);

        vm.RefreshCommand.Execute(null);

        vm.Devices.ShouldNotContain(d => d.Device.InstanceId == GpuId);
        _w.Set.Items.ShouldBeEmpty();
    }

    [Fact]
    public void Inventory_failure_shows_warning_not_crash()
    {
        _devices.Throw = true;
        var vm = Vm();
        vm.Devices.ShouldBeEmpty();
        vm.Warning.ShouldNotBeNull();
    }

    public void Dispose() => _w.Dispose();
}
