using ApexRig.Core.Catalog;
using ApexRig.Core.Dynamic;
using ApexRig.Core.Engine;
using ApexRig.Core.Journal;
using ApexRig.Core.Platform;
using ApexRig.Core.Tests.Fakes;
using static ApexRig.Core.Tests.Fakes.TweakBuilder;

namespace ApexRig.Core.Tests.Dynamic;

/// <summary>Fixes from the Phase 3 final review (C1, I2–I5).</summary>
public sealed class DynamicReviewFixTests : IDisposable
{
    private static readonly IReadOnlyList<PowerSettingRef> PowerRefs = PowerSettingsReference.LoadEmbedded();
    private static readonly IReadOnlyList<MsiClassRef> MsiRefs = MsiReference.LoadEmbedded();
    private static readonly Guid B = FakePower.Balanced;
    private const string GpuId = @"PCI\VEN_10DE&DEV_2684&SUBSYS_16F110DE&REV_A1\4&2B2D3D51&0&0008";

    private readonly string _dir = Directory.CreateTempSubdirectory("apexrig-dyn").FullName;
    private readonly FakePower _power = new();
    private readonly FakeDevices _devices = new();

    public DynamicReviewFixTests()
    {
        foreach (var r in PowerRefs) _power.Values[(B, r.Subgroup, r.Setting)] = (1, 1);
        _devices.Devices.Add(FakeDevices.Gpu(GpuId));
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private DynamicRequestFile File(string name) => new(Path.Combine(_dir, name));
    private PowerTweakSource Power() => new(_power, PowerRefs, File("power-requests.json"));
    private MsiTweakSource Msi() => new(_devices, MsiRefs, File("msi-requests.json"));
    private static PowerSettingRef Ref(string key) => PowerRefs.Single(r => r.Key == key);

    // ---- C1: requests survive an app restart, so History can still undo them ----

    [Fact]
    public void Power_requests_survive_restart()
    {
        Power().Request(B, "cpu-min-state", 100, 5);
        var restarted = Power().Generate().ShouldHaveSingleItem();
        restarted.Id.ShouldBe(PowerTweakSource.IdFor(B, "cpu-min-state"));
        ((PowerSettingAction)restarted.Actions[0]).Ac.ShouldBe(100u);
    }

    [Fact]
    public void Msi_requests_survive_restart()
    {
        var s = Msi();
        s.RequestMode(GpuId, MsiMode.Off);
        s.RequestPriority(GpuId, InterruptPriority.High);
        Msi().Generate().Select(t => t.Id).ShouldBe([MsiTweakSource.ModeId(GpuId), MsiTweakSource.PriorityId(GpuId)], ignoreOrder: true);
    }

    [Fact]
    public void Revert_after_restart_is_planned_not_skipped()
    {
        Msi().RequestMode(GpuId, MsiMode.Off);
        var catalog = new TweakCatalog(Msi().Generate());
        var set = new ChangeSet();
        set.Set(MsiTweakSource.ModeId(GpuId), ChangeKind.Revert);
        var plan = new BatchPlanner(catalog, new Dictionary<string, TweakStatus>()).Plan(set);
        plan.Skipped.ShouldBeEmpty();
        plan.Changes.ShouldHaveSingleItem().Kind.ShouldBe(ChangeKind.Revert);
    }

    [Fact]
    public void Persisted_hostile_or_invalid_entries_are_dropped()
    {
        System.IO.File.WriteAllText(Path.Combine(_dir, "msi-requests.json"),
            """[{"InstanceId":"PCI\\VEN_1\\..\\..\\SOFTWARE","Mode":"On"},{"InstanceId":"PCI\\VEN_1\n","Mode":"On"},""" +
            """{"InstanceId":"PCI\\VEN_10DE&DEV_2684&SUBSYS_16F110DE&REV_A1\\4&2B2D3D51&0&0008","Mode":"Off"}]""");
        System.IO.File.WriteAllText(Path.Combine(_dir, "power-requests.json"),
            $$"""[{"Scheme":"{{B}}","Key":"no-such","Ac":1,"Dc":1,"BaseAc":0,"BaseDc":0},""" +
            $$"""{"Scheme":"{{B}}","Key":"cpu-min-state","Ac":500,"Dc":1,"BaseAc":0,"BaseDc":0}]""");

        Msi().Generate().ShouldHaveSingleItem().Title.ShouldEndWith("MSI off");
        Power().Generate().ShouldBeEmpty();
    }

    [Fact]
    public void Corrupt_request_file_loads_empty()
    {
        System.IO.File.WriteAllText(Path.Combine(_dir, "power-requests.json"), "{ not json");
        Power().Generate().ShouldBeEmpty();
        System.IO.File.WriteAllText(Path.Combine(_dir, "msi-requests.json"), new string('[', 10));
        Msi().Generate().ShouldBeEmpty();
    }

    // ---- I3: setting a value back after applying stages a real write ----

    [Fact]
    public void Setting_back_after_apply_keeps_a_tweak_that_writes_the_old_value()
    {
        var s = Power();
        s.Request(B, "cpu-min-state", 100, 5);
        var r = Ref("cpu-min-state");
        _power.Values[(B, r.Subgroup, r.Setting)] = (100, 5);   // applied

        s.Request(B, "cpu-min-state", 1, 1);

        var a = (PowerSettingAction)s.Generate().ShouldHaveSingleItem().Actions[0];
        (a.Ac, a.Dc).ShouldBe((1u, 1u));
    }

    [Fact]
    public void Request_equal_to_current_with_no_earlier_request_creates_nothing()
    {
        var s = Power();
        s.Request(B, "cpu-min-state", 1, 1);
        s.Generate().ShouldBeEmpty();
    }

    // ---- I4: skipped dynamic reverts say why and what to do ----

    [Fact]
    public void Skipped_msi_revert_explains_reconnect_or_restore_point()
    {
        var set = new ChangeSet();
        set.Set("msi.0123456789.mode", ChangeKind.Revert);
        var msg = new BatchPlanner(new TweakCatalog([]), new Dictionary<string, TweakStatus>()).Plan(set).Skipped.Single().Message;
        msg.ShouldContain("device");
        msg.ShouldContain("Reconnect");
        msg.ShouldContain("restore point");
        msg.ShouldNotContain("version");
    }

    [Fact]
    public void Skipped_power_plan_revert_explains_plan_is_gone()
    {
        var set = new ChangeSet();
        set.Set("power.8c5e7fda.cpu-min-state", ChangeKind.Revert);
        var msg = new BatchPlanner(new TweakCatalog([]), new Dictionary<string, TweakStatus>()).Plan(set).Skipped.Single().Message;
        msg.ShouldContain("power plan");
        msg.ShouldContain("restore point");
    }

    // ---- I5: reverting onto a deleted plan is skipped, not failed ----

    [Fact]
    public void Revert_onto_deleted_plan_is_skipped_not_failed()
    {
        var custom = _power.Duplicate(B, "Custom");
        _power.Active = custom;
        var usb = Ref("usb-selective-suspend");
        var tweak = Safe("power.usb").WithActions(new PowerSettingAction(null, usb.Subgroup, usb.Setting, 0, 0, 1, 1));
        var c = TweakBuilder.Catalog(tweak);
        var h = new ActionDispatcher(new FakeRegistry(), new FakeServices(), new FakeTasks(), _power);
        var journal = new MemoryJournal();
        var exec = new BatchExecutor(h, journal, new FakeRestorePoints(), new FakeShell(), null, TimeProvider.System);
        BatchPlan Plan(ChangeKind k)
        {
            var set = new ChangeSet();
            set.Set("power.usb", k);
            return new BatchPlanner(c, new StateDetector(h, new FakeWindowsInfo(), new FakeConditions(), null).DetectAll(c)).Plan(set);
        }

        exec.Execute(Plan(ChangeKind.Apply), RestorePointChoice.Default).Items.Single().Outcome.ShouldBe(ItemOutcome.Applied);
        _power.Active = B;
        _power.Delete(custom);

        exec.Execute(Plan(ChangeKind.Revert), RestorePointChoice.Default).Items.Single().Outcome.ShouldBe(ItemOutcome.SkippedTargetMissing);
        _power.Calls.ShouldNotContain(c2 => c2.StartsWith($"write {B}"));
    }

    // ---- I2: Windows Defaults never rewrites power plan settings ----

    [Fact]
    public void Windows_defaults_skip_power_settings()
    {
        var usb = Ref("usb-selective-suspend");
        _power.Values[(B, usb.Subgroup, usb.Setting)] = (0, 0);   // active plan is off the "default"
        var c = TweakBuilder.Catalog(Safe("power.usb").WithActions(new PowerSettingAction(null, usb.Subgroup, usb.Setting, 0, 0, 1, 1)));
        var h = new ActionDispatcher(new FakeRegistry(), new FakeServices(), new FakeTasks(), _power);
        var status = new StateDetector(h, new FakeWindowsInfo(), new FakeConditions(), null).DetectAll(c);
        WindowsDefaults.Build(c, status, h).Items.ShouldBeEmpty();
    }
}
