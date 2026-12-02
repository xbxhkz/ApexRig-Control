using ApexRig.Core.Catalog;
using ApexRig.Core.Dynamic;
using ApexRig.Core.Engine;
using ApexRig.Core.Journal;
using ApexRig.Core.Platform;
using ApexRig.Core.Tests.Fakes;

namespace ApexRig.Core.Tests.Dynamic;

public class MsiTweakSourceTests
{
    private const string RealGpuId = @"PCI\VEN_10DE&DEV_2684&SUBSYS_16F110DE&REV_A1\4&2B2D3D51&0&0008";
    private const string MsiPath = @"\Device Parameters\Interrupt Management\MessageSignaledInterruptProperties";
    private const string AffinityPath = @"\Device Parameters\Interrupt Management\Affinity Policy";

    private readonly FakeDevices _devices = new();
    private readonly MsiTweakSource _source;

    public MsiTweakSourceTests()
    {
        _devices.Devices.Add(FakeDevices.Gpu(RealGpuId));
        _devices.Devices.Add(FakeDevices.Nvme());
        _source = new MsiTweakSource(_devices, MsiReference.LoadEmbedded());
    }

    [Fact]
    public void RequestMode_generates_registry_action_under_enum_key()
    {
        _source.RequestMode(RealGpuId, MsiMode.On);

        var t = _source.Generate().ShouldHaveSingleItem();
        t.Id.ShouldBe($"msi.{MsiTweakSource.DeviceKey(RealGpuId)}.mode");
        t.Title.ShouldBe("NVIDIA GeForce RTX 4090: MSI on");
        t.Category.ShouldBe("Interrupts (MSI)");
        t.Tier.ShouldBe(Tier.Advanced);
        t.Restart.ShouldBe(RestartKind.Reboot);
        t.Breaks.Select(b => b.Feature).ShouldBe(["Device may stop working until reverted"]);
        t.Actions.ShouldHaveSingleItem().ShouldBe(new RegistrySetAction(RegHive.Machine,
            $@"SYSTEM\CurrentControlSet\Enum\{RealGpuId}{MsiPath}", "MSISupported", new RegistryValue(RegKind.DWord, 1u), null));
    }

    [Fact]
    public void RequestMode_off_writes_zero_and_replaces_on()
    {
        _source.RequestMode(RealGpuId, MsiMode.On);
        _source.RequestMode(RealGpuId, MsiMode.Off);
        var t = _source.Generate().ShouldHaveSingleItem();
        t.Title.ShouldEndWith("MSI off");
        ((RegistrySetAction)t.Actions[0]).Value.ShouldBe(new RegistryValue(RegKind.DWord, 0u));
    }

    [Fact]
    public void Device_key_is_stable_case_insensitive_and_lowercase_hex()
    {
        var k = MsiTweakSource.DeviceKey(RealGpuId);
        k.Length.ShouldBe(10);
        k.ShouldMatch("^[0-9a-f]{10}$");
        MsiTweakSource.DeviceKey(RealGpuId.ToLowerInvariant()).ShouldBe(k);
    }

    [Fact]
    public void Storage_device_tweak_is_critical_with_recovery()
    {
        _source.RequestMode(FakeDevices.Nvme().InstanceId, MsiMode.On);
        var t = _source.Generate().ShouldHaveSingleItem();
        t.Tier.ShouldBe(Tier.Critical);
        t.Recovery.ShouldNotBeNull();
        t.Recovery.ShouldContain("Safe Mode");
        t.Breaks.Select(b => b.Feature).ShouldBe(["Device may stop working until reverted", "Windows may not start"]);
    }

    [Fact]
    public void Priority_tweak_targets_affinity_policy()
    {
        _source.RequestPriority(RealGpuId, InterruptPriority.High);

        var t = _source.Generate().ShouldHaveSingleItem();
        t.Id.ShouldBe($"msi.{MsiTweakSource.DeviceKey(RealGpuId)}.priority");
        t.Title.ShouldBe("NVIDIA GeForce RTX 4090: interrupt priority High");
        t.Actions.ShouldHaveSingleItem().ShouldBe(new RegistrySetAction(RegHive.Machine,
            $@"SYSTEM\CurrentControlSet\Enum\{RealGpuId}{AffinityPath}", "DevicePriority", new RegistryValue(RegKind.DWord, 3u), null));
    }

    [Fact]
    public void Mode_and_priority_for_one_device_are_two_tweaks()
    {
        _source.RequestMode(RealGpuId, MsiMode.On);
        _source.RequestPriority(RealGpuId, InterruptPriority.High);
        _source.Generate().Count.ShouldBe(2);
    }

    [Theory]
    [InlineData(@"PCI\VEN_1\..\..\SOFTWARE")]
    [InlineData("PCI\\VEN_1\"x")]
    [InlineData("PCI\\VEN_1\nx")]
    [InlineData("PCI/VEN_1/x")]
    [InlineData("PCI\\VEN_1\n")]
    [InlineData("")]
    public void Unsafe_instance_ids_get_no_tweaks(string id)
    {
        MsiTweakSource.IsSafeInstanceId(id).ShouldBeFalse();
        _devices.Devices.Add(FakeDevices.Gpu(id));
        Should.Throw<ArgumentException>(() => _source.RequestMode(id, MsiMode.On));
        Should.Throw<ArgumentException>(() => _source.RequestPriority(id, InterruptPriority.High));
        _source.Generate().ShouldBeEmpty();
    }

    [Theory]
    [InlineData(RealGpuId)]
    [InlineData(@"PCI\VEN_8086&DEV_7A60&SUBSYS_7D251462&REV_11\3&11583659&0&A0")]
    [InlineData(@"PCI\VEN_1022&DEV_1483&SUBSYS_14531022&REV_00\{4D36E97D-E325-11CE-BFC1-08002BE10318}#1")]
    public void Real_world_ids_are_safe(string id) => MsiTweakSource.IsSafeInstanceId(id).ShouldBeTrue();

    [Fact]
    public void Request_for_absent_device_generates_nothing()
    {
        _source.RequestMode(@"PCI\VEN_FFFF&DEV_0000\1&1", MsiMode.On);
        _source.Generate().ShouldBeEmpty();
    }

    [Fact]
    public void Removed_device_drops_tweak_and_revert_is_skipped()
    {
        _source.RequestMode(RealGpuId, MsiMode.On);
        var id = _source.Generate().Single().Id;
        _devices.Devices.RemoveAll(d => d.InstanceId == RealGpuId);

        _source.Generate().ShouldBeEmpty();
        var set = new ChangeSet();
        set.Set(id, ChangeKind.Revert);
        var plan = new BatchPlanner(new TweakCatalog(_source.Generate()), new Dictionary<string, TweakStatus>()).Plan(set);
        plan.Blocking.ShouldBeEmpty();
        plan.Skipped.ShouldHaveSingleItem().TweakId.ShouldBe(id);
    }

    [Fact]
    public void Generated_tweaks_pass_CatalogValidator()
    {
        _devices.Devices.Add(FakeDevices.LegacyOnly());
        foreach (var d in _devices.Devices)
        {
            _source.RequestMode(d.InstanceId, MsiMode.On);
            _source.RequestPriority(d.InstanceId, InterruptPriority.High);
        }
        var tweaks = _source.Generate();
        tweaks.Count.ShouldBe(6);
        CatalogValidator.Validate(new TweakCatalog(tweaks), KnownConditions.All)
            .Select(e => $"{e.TweakId} [{e.Rule}] {e.Message}").ShouldBeEmpty();
    }

    [Fact]
    public void Inventory_failure_propagates_so_CatalogState_skips_the_source()
    {
        _source.RequestMode(RealGpuId, MsiMode.On);
        _devices.Throw = true;
        Should.Throw<InvalidOperationException>(() => _source.Generate());
    }

    [Fact]
    public void Executor_I3_check_accepts_matching_and_rejects_other_device()
    {
        var otherId = FakeDevices.Nvme().InstanceId;
        _source.RequestMode(RealGpuId, MsiMode.On);
        var catalog = new TweakCatalog(_source.Generate());
        var tweakId = catalog.Tweaks.Single().Id;

        (ItemOutcome outcome, FakeRegistry reg) Revert(string snapshotDeviceId)
        {
            var reg = new FakeRegistry();
            var handler = new ActionDispatcher(reg, new FakeServices(), new FakeTasks());
            reg.Seed(RegHive.Machine, $@"SYSTEM\CurrentControlSet\Enum\{RealGpuId}{MsiPath}", "MSISupported", new RegistryValue(RegKind.DWord, 1u));
            var journal = new MemoryJournal();
            journal.Append(new JournalEntry(Guid.NewGuid(), DateTimeOffset.UtcNow, JournalKind.Before, tweakId, JournalEntry.MachineTarget, 0,
                new RegistrySnapshot(RegHive.Machine, $@"SYSTEM\CurrentControlSet\Enum\{snapshotDeviceId}{MsiPath}", "MSISupported", null), null));
            var status = new StateDetector(handler, new FakeWindowsInfo(), new FakeConditions(), null).DetectAll(catalog);
            var set = new ChangeSet();
            set.Set(tweakId, ChangeKind.Revert);
            var r = new BatchExecutor(handler, journal, new FakeRestorePoints(), new FakeShell(), null, TimeProvider.System)
                .Execute(new BatchPlanner(catalog, status).Plan(set), RestorePointChoice.Default);
            return (r.Items.Single().Outcome, reg);
        }

        Revert(RealGpuId).outcome.ShouldNotBe(ItemOutcome.Failed);
        Revert(otherId).outcome.ShouldBe(ItemOutcome.Failed);
    }
}
