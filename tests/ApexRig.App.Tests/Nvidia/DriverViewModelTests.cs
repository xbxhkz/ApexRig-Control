using ApexRig.App.Nvidia;
using ApexRig.App.Tests.Apply;
using ApexRig.App.Tests.Presets;
using ApexRig.Core.Catalog;
using ApexRig.Core.Journal;
using ApexRig.Core.NvidiaDriver;
using ApexRig.Core.NvidiaDriver.DeepClean;
using ApexRig.Core.Platform;
using ApexRig.Core.Tests.Fakes;

namespace ApexRig.App.Tests.Nvidia;

public sealed class DriverViewModelTests : IDisposable
{
    private const long GB = 1024L * 1024 * 1024;
    private readonly TestWorld _w = new();
    private readonly FakeGpu _gpu = new();
    private readonly FakeCatalog _catalog = new();
    private readonly FakePipeline _pipeline = new();
    private readonly FakeDevices _devices = new();
    private readonly FakeDisk _disk = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly FakeFiles _files = new();

    public void Dispose()
    {
        _w.Dispose();
        if (Directory.Exists(_dcRoot)) Directory.Delete(_dcRoot, true);
    }

    /// <summary>NVIDIA packages installed on the PC now (the uninstall list); throws when <see cref="_installedFails"/>.</summary>
    private readonly List<string> _installed = ["Display.Driver"];
    private bool _installedFails;

    private DriverViewModel Vm() => new(_w.State, _gpu, _catalog, _pipeline, _devices, _w.Conditions, _disk, _w.Settings, _dialogs, _files,
        installedPackages: Installed);

    private IReadOnlyList<string> Installed() =>
        _installedFails ? throw new System.Security.SecurityException("registry denied") : _installed.ToList();

    private static ComponentRow Row(DriverViewModel vm, string package) => vm.Components.Single(c => c.Package == package);
    private static IEnumerable<string> On(DriverViewModel vm) => vm.Components.Where(c => c.IsOn).Select(c => c.Package);
    private void Advanced() => _w.Settings.Update(s => s with { AdvancedMode = true });

    private async Task<DriverViewModel> Ready()
    {
        Advanced();
        var vm = Vm();
        await vm.LoadReleasesCommand.ExecuteAsync(null);
        return vm;
    }

    [Fact]
    public void Defaults_match_reference_and_hardware()
    {
        var vm = Vm();
        vm.GpuName.ShouldBe("NVIDIA GeForce RTX 5080 Laptop GPU");
        vm.CurrentVersion.ShouldBe("591.47");
        // Desktop with no NVIDIA audio or USB-C: those rows (and laptop NVPCF) aren't shown at all.
        vm.Components.Select(c => c.Package).ShouldNotContain("HDAudio.Driver");
        vm.Components.Select(c => c.Package).ShouldNotContain("USBC");
        vm.Components.Select(c => c.Package).ShouldNotContain("NVPCF");
        On(vm).ShouldBe(["Display.Driver", "Display.NvApp.NvCPL", "Display.PhysX"], ignoreOrder: true);
        Row(vm, "Display.NvApp").IsOn.ShouldBeFalse();
    }

    [Fact]
    public void Hardware_rows_shown_and_on_when_present()
    {
        _devices.Devices.Add(Pci(@"PCI\VEN_10DE&DEV_22BC&SUBSYS_1&REV_A1\4&2", 0x0403));   // NVIDIA HD audio
        _devices.Devices.Add(Pci(@"PCI\VEN_10DE&DEV_1AD8&SUBSYS_1&REV_A1\4&3", 0x0C03));   // NVIDIA USB-C controller
        _devices.Devices.Add(Pci(@"PCI\VEN_8086&DEV_A0C8&SUBSYS_1&REV_20\3&1", 0x0403));   // Intel audio: not NVIDIA's
        _w.Conditions.Set(KnownConditions.IsLaptop, true);
        var vm = Vm();
        Row(vm, "HDAudio.Driver").IsOn.ShouldBeTrue();
        Row(vm, "USBC").IsOn.ShouldBeTrue();
        Row(vm, "NVPCF").IsOn.ShouldBeTrue();
    }

    [Fact]
    public void Turning_on_app_pulls_in_telemetry_and_shows_why()
    {
        var vm = Vm();
        Row(vm, "Display.NvApp").IsOn = true;

        foreach (var p in new[] { "NvTelemetry", "ShadowPlay", "NvDLISR", "VirtualAudio.Driver" })
        {
            Row(vm, p).IsOn.ShouldBeTrue(p);
            Row(vm, p).PulledInBy.ShouldNotBeNull(p);
        }
        Row(vm, "NvTelemetry").PulledInBy.ShouldBe("Needed by NVIDIA App");
        Row(vm, "VirtualAudio.Driver").PulledInBy.ShouldBe("Needed by NVIDIA App"); // via ShadowPlay
        Row(vm, "Display.NvApp").PulledInBy.ShouldBeNull();
        Row(vm, "FrameViewSdk").IsOn.ShouldBeFalse();

        // Turning off something the app needs turns the app off too, and says so.
        Row(vm, "NvTelemetry").IsOn = false;
        Row(vm, "Display.NvApp").IsOn.ShouldBeFalse();
        Row(vm, "NvTelemetry").IsOn.ShouldBeFalse();
        Row(vm, "ShadowPlay").IsOn.ShouldBeFalse();
        vm.ComponentNotice.ShouldNotBeNull().ShouldContain("NVIDIA App");
    }

    [Fact]
    public void Display_driver_cannot_be_turned_off()
    {
        var vm = Vm();
        var d = Row(vm, "Display.Driver");
        d.IsRequired.ShouldBeTrue();
        d.CanToggle.ShouldBeFalse();
        d.IsOn = false;
        d.IsOn.ShouldBeTrue();
    }

    [Fact]
    public async Task Build_disabled_without_advanced_or_space()
    {
        var vm = Vm();
        await vm.LoadReleasesCommand.ExecuteAsync(null);
        vm.SelectedRelease.ShouldNotBeNull();
        vm.CanBuild.ShouldBeFalse();                  // not Advanced
        Advanced();
        vm.CanBuild.ShouldBeTrue();

        _disk.Free[@"D:\"] = 5 * GB;
        vm.WorkFolder = @"D:\ApexRig-NvidiaDriver";
        vm.HasEnoughSpace.ShouldBeFalse();
        vm.FreeSpaceText.ShouldContain("5.0 GB");
        vm.CanBuild.ShouldBeFalse();
    }

    [Fact]
    public async Task Releases_listed_newest_first_for_branch()
    {
        var vm = await Ready();
        vm.Releases.Select(r => r.Version).ShouldBe(["621.47", "591.47"]);
        vm.SelectedRelease!.Version.ShouldBe("621.47");
        _catalog.Queries.ShouldBe([("NVIDIA GeForce RTX 5080 Laptop GPU", DriverBranch.GameReady)]);

        vm.IsStudio = true;                           // switching branch loads that branch's list
        _catalog.Queries[^1].Branch.ShouldBe(DriverBranch.Studio);
        vm.Releases.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task No_releases_explains_why()
    {
        _catalog.Pfid = null;
        var vm = await Ready();
        vm.Releases.ShouldBeEmpty();
        vm.ReleaseStatus.ShouldContain("NVIDIA");
        vm.CanBuild.ShouldBeFalse();
    }

    [Fact]
    public async Task Build_runs_pipeline_and_shows_steps()
    {
        var vm = await Ready();
        Row(vm, "Display.NvApp").IsOn = true;
        await vm.BuildCommand.ExecuteAsync(null);

        _dialogs.Calls.ShouldBe(["critical:1"]);
        var plan = _pipeline.Plans.ShouldHaveSingleItem();
        plan.Release.Version.ShouldBe("621.47");
        plan.WorkFolder.ShouldBe(Path.Combine(@"E:\ApexRig-NvidiaDriver", "621.47"));   // drive with most space
        plan.Keep.ShouldContain("Display.NvApp");
        plan.Keep.ShouldContain("NvTelemetry");
        plan.Keep.ShouldNotContain("FrameViewSdk");
        plan.RestorePoint.ShouldBe(RestorePointChoice.Default);

        vm.Steps.Single(s => s.Step == DriverStep.Download).State.ShouldBe(StepState.Done);
        vm.Steps.Single(s => s.Step == DriverStep.Install).State.ShouldBe(StepState.Done);
        vm.Log.ShouldContain("50%");
        vm.ResultText.ShouldContain("installed");
        vm.IsRunning.ShouldBeFalse();
        vm.CanFallback.ShouldBeFalse();
        vm.CanDeleteWorkFolder.ShouldBeTrue();
    }

    [Fact]
    public void Install_type_defaults_to_clean()
    {
        var vm = Vm();
        vm.InstallType.ShouldBe(DriverInstallType.Clean);
    }

    [Fact]
    public async Task Plan_carries_install_type()
    {
        var vm = await Ready();
        await vm.BuildCommand.ExecuteAsync(null);
        _pipeline.Plans[0].InstallType.ShouldBe(DriverInstallType.Clean);

        vm.InstallType = DriverInstallType.KeepSettings;
        await vm.BuildCommand.ExecuteAsync(null);
        _pipeline.Plans[1].InstallType.ShouldBe(DriverInstallType.KeepSettings);
    }

    // ---- clean install: what it uninstalls (final review findings 1 and 2) ----

    [Fact]
    public async Task Clean_install_keeps_installed_hardware_drivers_whose_rows_were_never_shown()
    {
        // A laptop whose NVIDIA HD Audio function is hidden (no HDMI/DP audio display) and laptop detection failed:
        // none of the hardware rows is shown, but the drivers are installed.
        _installed.AddRange(["HDAudio.Driver", "USBC", "NVPCF", "Display.NvApp"]);
        var vm = await Ready();
        vm.Components.Select(c => c.Package).ShouldNotContain("HDAudio.Driver");
        await vm.BuildCommand.ExecuteAsync(null);

        var plan = _pipeline.Plans.ShouldHaveSingleItem();
        plan.Keep.ShouldContain("HDAudio.Driver");                       // kept, so the new package updates it too
        plan.Keep.ShouldContain("USBC");
        plan.Keep.ShouldContain("NVPCF");
        plan.Keep.ShouldNotContain("Display.NvApp");                     // shown and unchecked: removed as before
        DriverBuildPipeline.PackagesToRemove(_installed, plan.Keep).ShouldBe(["Display.NvApp"]);
    }

    [Fact]
    public async Task Hidden_rows_not_installed_stay_out_of_the_package()
    {
        var vm = await Ready();
        await vm.BuildCommand.ExecuteAsync(null);
        var keep = _pipeline.Plans.ShouldHaveSingleItem().Keep;
        keep.ShouldNotContain("HDAudio.Driver");
        keep.ShouldNotContain("USBC");
        keep.ShouldNotContain("NVPCF");
    }

    [Fact]
    public async Task Unreadable_installed_list_keeps_every_hidden_row()
    {
        _installedFails = true;
        var vm = await Ready();
        await vm.BuildCommand.ExecuteAsync(null);
        var keep = _pipeline.Plans.ShouldHaveSingleItem().Keep;
        keep.ShouldContain("HDAudio.Driver");
        keep.ShouldContain("USBC");
        keep.ShouldContain("NVPCF");
    }

    [Fact]
    public async Task Clean_confirmation_lists_what_is_uninstalled_and_reset()
    {
        _installed.AddRange(["Display.NvApp", "ShadowPlay", "Display.NvApp.NvCPL", "SomethingOld", "HDAudio.Driver"]);
        var vm = await Ready();
        await vm.BuildCommand.ExecuteAsync(null);

        var critical = _dialogs.Critical.ShouldHaveSingleItem().ShouldHaveSingleItem();
        var uninstalled = critical.Breaks.Single(b => b.Feature == "Uninstalled first").Detail;
        uninstalled.ShouldContain("NVIDIA App");                          // friendly titles where known
        uninstalled.ShouldContain("ShadowPlay (recording and overlay)");
        uninstalled.ShouldContain("SomethingOld");                        // unknown packages by name
        uninstalled.ShouldNotContain("NVIDIA Control Panel");             // kept
        uninstalled.ShouldNotContain("HD Audio");                         // hidden row, installed: kept
        uninstalled.ShouldNotContain("Graphics driver");
        critical.Breaks.Single(b => b.Feature == "NVIDIA settings").Detail
            .ShouldContain("All NVIDIA 3D/profile settings (yours and ApexRig's) return to NVIDIA's defaults");
    }

    [Fact]
    public async Task Clean_confirmation_with_nothing_to_uninstall_still_mentions_the_reset()
    {
        var vm = await Ready();
        await vm.BuildCommand.ExecuteAsync(null);
        var critical = _dialogs.Critical.ShouldHaveSingleItem().ShouldHaveSingleItem();
        critical.Breaks.ShouldNotContain(b => b.Feature == "Uninstalled first");
        critical.Breaks.ShouldContain(b => b.Feature == "NVIDIA settings");
    }

    [Fact]
    public async Task Keep_settings_confirmation_uninstalls_and_resets_nothing()
    {
        _installed.AddRange(["Display.NvApp", "ShadowPlay"]);
        var vm = await Ready();
        vm.InstallType = DriverInstallType.KeepSettings;
        await vm.BuildCommand.ExecuteAsync(null);
        var critical = _dialogs.Critical.ShouldHaveSingleItem().ShouldHaveSingleItem();
        critical.Breaks.ShouldNotContain(b => b.Feature == "Uninstalled first");
        critical.Breaks.ShouldNotContain(b => b.Feature == "NVIDIA settings");
    }

    [Fact]
    public async Task Clean_steps_are_listed_only_for_clean_install()
    {
        var vm = await Ready();
        await vm.BuildCommand.ExecuteAsync(null);
        vm.Steps.Select(s => s.Step).ShouldContain(DriverStep.RemoveOld);
        vm.Steps.Select(s => s.Step).ShouldContain(DriverStep.ClearCaches);

        vm.InstallType = DriverInstallType.KeepSettings;
        await vm.BuildCommand.ExecuteAsync(null);
        vm.Steps.Select(s => s.Step).ShouldNotContain(DriverStep.RemoveOld);
        vm.Steps.Select(s => s.Step).ShouldNotContain(DriverStep.ClearCaches);
    }

    [Fact]
    public async Task Declining_critical_confirmation_runs_nothing()
    {
        _dialogs.CriticalAnswer = false;
        var vm = await Ready();
        await vm.BuildCommand.ExecuteAsync(null);
        _pipeline.Plans.ShouldBeEmpty();
    }

    [Fact]
    public async Task Restore_point_blocked_asks_and_reruns_with_choice()
    {
        _pipeline.Results.Enqueue(new DriverResult(false, false, false, "No restore point", [],
            new RestorePointResult(RestorePointOutcome.RateLimited, null)));
        _dialogs.BlockedAnswers.Enqueue(RestorePointChoice.LiftLimitOnce);
        var vm = await Ready();
        await vm.BuildCommand.ExecuteAsync(null);

        _dialogs.Calls.ShouldBe(["critical:1", "blocked:RateLimited"]);
        _pipeline.Plans.Select(p => p.RestorePoint).ShouldBe([RestorePointChoice.Default, RestorePointChoice.LiftLimitOnce]);
        vm.ResultText.ShouldContain("installed");
    }

    [Fact]
    public async Task Failure_offers_fallback_button()
    {
        _pipeline.Results.Enqueue(new DriverResult(false, false, true, @"NVIDIA's installer stopped with code 5. Its logs are in C:\ProgramData\NVIDIA.", []));
        var vm = await Ready();
        await vm.BuildCommand.ExecuteAsync(null);

        vm.CanFallback.ShouldBeTrue();
        vm.ResultText.ShouldContain("code 5");
        vm.Steps.Single(s => s.Step == DriverStep.Install).State.ShouldBe(StepState.Failed);

        await vm.FallbackCommand.ExecuteAsync(null);
        _pipeline.FallbackPlans.ShouldHaveSingleItem().Keep.ShouldBe(_pipeline.Plans[0].Keep);
        _dialogs.Calls.Count(c => c.StartsWith("critical", StringComparison.Ordinal)).ShouldBe(2);
        vm.CanFallback.ShouldBeFalse();
    }

    [Fact]
    public async Task Cancel_stops_the_run()
    {
        _pipeline.WaitForCancel = true;
        var vm = await Ready();
        var run = vm.BuildCommand.ExecuteAsync(null);
        vm.IsRunning.ShouldBeTrue();
        vm.CancelCommand.Execute(null);
        await run;
        vm.IsRunning.ShouldBeFalse();
        vm.ResultText.ShouldContain("Cancelled");
    }

    [Fact]
    public void Default_work_folder_is_drive_with_most_space()
    {
        var vm = Vm();
        vm.WorkFolder.ShouldBe(@"E:\ApexRig-NvidiaDriver");
        vm.FreeSpaceText.ShouldContain("200.0 GB");
        vm.HasEnoughSpace.ShouldBeTrue();
    }

    [Fact]
    public async Task Browse_changes_folder_under_an_apexrig_subfolder()
    {
        _files.FolderResult = @"D:\Stuff";
        _disk.Free[@"D:\"] = 50 * GB;
        var vm = Vm();
        await vm.BrowseFolderCommand.ExecuteAsync(null);
        vm.WorkFolder.ShouldBe(@"D:\Stuff\ApexRig-NvidiaDriver");
    }

    [Fact]
    public void No_nvidia_gpu_says_so()
    {
        _gpu.Gpu = null;
        var vm = Vm();
        vm.IsAvailable.ShouldBeFalse();
        vm.GpuName.ShouldContain("No NVIDIA");
    }

    private static PciDevice Pci(string id, int cls) => new(id, "dev", Guid.Empty, cls, InterruptSupport.Msi, 1, null);

    // ---- deep clean ----

    private readonly string _dcRoot = Directory.CreateTempSubdirectory("apexrig-dcvm").FullName;
    private readonly List<string> _dcCalls = [];
    private readonly MemoryJournal _journal = new();
    private readonly FlakyJournal _appJournal;

    public DriverViewModelTests() => _appJournal = new FlakyJournal(_journal);
    private Exception? _clearThrows;
    private Exception? _bitLockerThrows;
    private bool _bitLockerOn;
    private bool _serviceRunning;
    private string DcWork => Path.Combine(_dcRoot, "ApexRig-NvidiaDriver", "621.47");
    private string DcState => Path.Combine(DcWork, DeepCleanStateFile.FileName);
    private static readonly Guid DcBatch = Guid.Parse("6f9619ff-8b86-d011-b42d-00cf4fc964ff");

    private DeepCleanSupport Support(bool enabled = true, bool portable = true)
    {
        var safeBoot = new DcSafeBoot(_dcCalls, () => _clearThrows);
        var service = new DcService(_dcCalls);
        var installer = new DcInstaller(_dcCalls);
        return new DeepCleanSupport(enabled, Path.Combine(_dcRoot, "app", "ApexRig-Control.exe"), portable,
            new DcBitLocker(() => _bitLockerThrows is { } ex ? throw ex : _bitLockerOn), safeBoot, service, _appJournal, TimeProvider.System,
            () => new DeepCleanRunner(safeBoot, service, new DcPlatform(_dcCalls),
                [new NvidiaFinish(installer, new DcSignature(), new DcCaches(), _journal, TimeProvider.System)], _journal, TimeProvider.System),
            () => _serviceRunning);
    }

    private DriverViewModel DeepVm(bool enabled = true, bool portable = true) =>
        new(_w.State, _gpu, _catalog, _pipeline, _devices, _w.Conditions, _disk, _w.Settings, _dialogs, _files, Support(enabled, portable));

    private void WriteDcState(DeepCleanStage stage, string? message = null)
    {
        Directory.CreateDirectory(Path.Combine(DcWork, "extracted", "NVI2"));
        DeepCleanStateFile.Write(DcState, new DeepCleanState(1, DcBatch, "621.47", ["Display.Driver"], DcWork, Path.Combine(DcWork, "extracted"),
            Path.Combine(DcWork, "ApexRig-Control.exe"), stage, false, message, [], DateTimeOffset.UtcNow));
        _w.Settings.Update(s => s with { DeepCleanFolder = DcWork });
    }

    [Fact]
    public void Deep_clean_off_every_time_tab_loads()
    {
        var vm = DeepVm();
        vm.DeepClean.ShouldBeFalse();
        vm.DeepClean = true;
        vm.DeepClean.ShouldBeTrue();
        vm.TabOpened();
        vm.DeepClean.ShouldBeFalse();
    }

    [Fact]
    public void Deep_clean_needs_clean_install_type()
    {
        var vm = DeepVm();
        vm.InstallType = DriverInstallType.KeepSettings;
        vm.CanDeepClean.ShouldBeFalse();
        vm.DeepClean = true;
        vm.DeepClean.ShouldBeFalse();

        vm.InstallType = DriverInstallType.Clean;
        vm.CanDeepClean.ShouldBeTrue();
        vm.DeepClean = true;
        vm.InstallType = DriverInstallType.KeepSettings;   // switching away turns it off
        vm.DeepClean.ShouldBeFalse();
    }

    [Fact]
    public void Deep_clean_hidden_and_unsettable_when_the_build_flag_is_off()
    {
        var vm = DeepVm(enabled: false);
        vm.IsDeepCleanAvailable.ShouldBeFalse();
        vm.CanDeepClean.ShouldBeFalse();
        vm.DeepClean = true;
        vm.DeepClean.ShouldBeFalse();

        Vm().IsDeepCleanAvailable.ShouldBeFalse();   // no deep-clean support wired at all
        DeepVm().IsDeepCleanAvailable.ShouldBeTrue();
    }

    [Fact]
    public async Task Deep_clean_build_confirms_worst_case_and_asks_about_bitlocker()
    {
        _bitLockerOn = true;
        Advanced();
        var vm = DeepVm();
        await vm.LoadReleasesCommand.ExecuteAsync(null);
        vm.DeepClean = true;
        await vm.BuildCommand.ExecuteAsync(null);

        _dialogs.Calls[0].ShouldBe("critical:1");
        _dialogs.Calls[1].ShouldStartWith("ask:");
        _dialogs.LastAsk.ShouldNotBeNull().ShouldContain("BitLocker");
        _dialogs.LastAsk.ShouldContain("bcdedit /deletevalue {current} safeboot");
        var critical = _dialogs.Critical.ShouldHaveSingleItem().ShouldHaveSingleItem();
        var text = string.Join(" ", critical.Breaks.Select(b => b.Detail)) + " " + critical.Recovery;
        text.ShouldContain("restarts twice");
        text.ShouldContain("Safe Mode");
        text.ShouldContain("basic display driver");
        text.ShouldContain("Roll Back Driver is no longer available");
        text.ShouldContain("bcdedit /deletevalue {current} safeboot");
        text.ShouldContain("msconfig");

        var plan = _pipeline.Plans.ShouldHaveSingleItem();
        plan.DeepClean.ShouldBeTrue();
        plan.SuspendBitLocker.ShouldBeTrue();
        _w.Settings.Current.DeepCleanFolder.ShouldBe(plan.WorkFolder);
        vm.Steps.Select(s => s.Step).ShouldContain(DriverStep.DeepClean);
        vm.Steps.Select(s => s.Step).ShouldNotContain(DriverStep.Install);
    }

    [Fact]
    public async Task Launch_undo_that_keeps_the_state_shows_the_banner_at_once()
    {
        // Launch couldn't switch Safe Mode off while undoing, so it kept the service and the state (and failed).
        _pipeline.OnRun = plan =>
        {
            Directory.CreateDirectory(Path.Combine(plan.WorkFolder, "extracted"));
            DeepCleanStateFile.Write(Path.Combine(plan.WorkFolder, DeepCleanStateFile.FileName), new DeepCleanState(1, DcBatch, "621.47",
                ["Display.Driver"], plan.WorkFolder, Path.Combine(plan.WorkFolder, "extracted"), Path.Combine(plan.WorkFolder, "ApexRig-Control.exe"),
                DeepCleanStage.Staged, false, null, [], DateTimeOffset.UtcNow));
        };
        _pipeline.Results.Enqueue(new DriverResult(false, false, false,
            "The deep clean couldn't start: shutdown failed. Choose Abandon on ApexRig's Driver tab before restarting.", []));
        Advanced();
        var vm = DeepVm();
        await vm.LoadReleasesCommand.ExecuteAsync(null);
        vm.WorkFolder = Path.Combine(_dcRoot, "ApexRig-NvidiaDriver");
        vm.DeepClean = true;
        await vm.BuildCommand.ExecuteAsync(null);

        vm.HasUnfinishedDeepClean.ShouldBeTrue();
        vm.DeepCleanBanner.ShouldNotBeNull();
        vm.AbandonDeepCleanCommand.CanExecute(null).ShouldBeTrue();
        vm.CanBuild.ShouldBeFalse();               // not even a normal install while it is unfinished
        vm.ResultText.ShouldContain("Abandon");    // the launch failure stays visible
    }

    [Fact]
    public async Task Bitlocker_declined_runs_nothing()
    {
        _bitLockerOn = true;
        _dialogs.AskAnswer = false;
        Advanced();
        var vm = DeepVm();
        await vm.LoadReleasesCommand.ExecuteAsync(null);
        vm.DeepClean = true;
        await vm.BuildCommand.ExecuteAsync(null);
        _pipeline.Plans.ShouldBeEmpty();
    }

    [Fact]
    public async Task Unreadable_bitlocker_status_runs_nothing()
    {
        _bitLockerThrows = new System.ComponentModel.Win32Exception(5, "Access is denied");
        Advanced();
        var vm = DeepVm();
        await vm.LoadReleasesCommand.ExecuteAsync(null);
        vm.DeepClean = true;
        await vm.BuildCommand.ExecuteAsync(null);
        _pipeline.Plans.ShouldBeEmpty();
        vm.ResultIsError.ShouldBeTrue();
        vm.ResultText.ShouldContain("BitLocker");
    }

    [Fact]
    public async Task Unprotected_drive_is_not_asked_about_bitlocker()
    {
        Advanced();
        var vm = DeepVm();
        await vm.LoadReleasesCommand.ExecuteAsync(null);
        vm.DeepClean = true;
        await vm.BuildCommand.ExecuteAsync(null);
        _dialogs.Calls.ShouldBe(["critical:1"]);
        _pipeline.Plans.ShouldHaveSingleItem().SuspendBitLocker.ShouldBeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Unfinished_state_shows_banner(bool flagOn)
    {
        WriteDcState(DeepCleanStage.DevicesRemoved);
        var vm = DeepVm(enabled: flagOn);   // an existing deep clean is always finishable, whatever the build flag

        vm.DeepCleanBanner.ShouldNotBeNull().ShouldContain("621.47");
        vm.HasUnfinishedDeepClean.ShouldBeTrue();
        vm.FinishDeepCleanCommand.CanExecute(null).ShouldBeTrue();
        vm.AbandonDeepCleanCommand.CanExecute(null).ShouldBeTrue();
        File.Exists(DcState).ShouldBeTrue();
    }

    [Fact]
    public void Unfinished_state_while_the_service_runs_cannot_be_finished_twice()
    {
        WriteDcState(DeepCleanStage.Installing);
        _serviceRunning = true;
        var vm = DeepVm();
        vm.DeepCleanBanner.ShouldNotBeNull().ShouldContain("still running");
        vm.FinishDeepCleanCommand.CanExecute(null).ShouldBeFalse();
        vm.AbandonDeepCleanCommand.CanExecute(null).ShouldBeFalse();
    }

    [Fact]
    public async Task Finish_runs_the_rest_in_this_session_and_shows_the_result()
    {
        WriteDcState(DeepCleanStage.DevicesRemoved);
        var vm = DeepVm();
        await vm.FinishDeepCleanCommand.ExecuteAsync(null);

        _dcCalls.ShouldContain("install");
        _dcCalls.ShouldNotContain("register");
        _dcCalls.ShouldNotContain("restart");
        vm.ResultIsSuccess.ShouldBeTrue(vm.ResultText);
        vm.ResultText.ShouldContain("621.47");
        vm.DeepCleanBanner.ShouldBeNull();
        File.Exists(DcState).ShouldBeFalse();
    }

    [Fact]
    public async Task Abandon_clears_safe_mode_removes_the_service_and_the_state()
    {
        WriteDcState(DeepCleanStage.Staged);
        var vm = DeepVm();
        await vm.AbandonDeepCleanCommand.ExecuteAsync(null);

        _dcCalls.ShouldBe(["safeboot.clear", "unregister"]);
        File.Exists(DcState).ShouldBeFalse();
        vm.DeepCleanBanner.ShouldBeNull();
        vm.HasUnfinishedDeepClean.ShouldBeFalse();
    }

    [Fact]
    public async Task Declining_abandon_does_nothing()
    {
        WriteDcState(DeepCleanStage.DevicesRemoved);
        var vm = DeepVm();
        _dialogs.AskAnswer = false;
        await vm.AbandonDeepCleanCommand.ExecuteAsync(null);

        _dialogs.LastAsk.ShouldNotBeNull().ShouldContain("basic display driver");
        _dcCalls.ShouldBeEmpty();
        File.Exists(DcState).ShouldBeTrue();
        vm.HasUnfinishedDeepClean.ShouldBeTrue();
    }

    [Fact]
    public async Task Abandon_when_a_windows_tool_cannot_start_keeps_the_state()
    {
        WriteDcState(DeepCleanStage.Staged);
        _clearThrows = new System.ComponentModel.Win32Exception(2, "bcdedit.exe couldn't be started");
        var vm = DeepVm();
        await vm.AbandonDeepCleanCommand.ExecuteAsync(null);

        vm.ResultIsError.ShouldBeTrue();
        vm.ResultText.ShouldContain("bcdedit /deletevalue {current} safeboot");
        _dcCalls.ShouldNotContain("unregister");
        File.Exists(DcState).ShouldBeTrue();
        vm.HasUnfinishedDeepClean.ShouldBeTrue();
    }

    [Fact]
    public void Merge_failure_keeps_the_state_and_retries_without_duplicates()
    {
        WriteDcState(DeepCleanStage.Done, "done");
        var at = DateTimeOffset.UtcNow;
        var portableFile = Path.Combine(DcWork, DeepCleanServiceHost.PortableJournalName);
        var portable = new FileJournal(portableFile);
        // Two notes written in the same instant: only their Detail tells them apart.
        portable.Append(new JournalEntry(DcBatch, at, JournalKind.Note, null, JournalEntry.MachineTarget, null, null, "Deep clean: removing NVIDIA devices"));
        portable.Append(new JournalEntry(DcBatch, at, JournalKind.Note, null, JournalEntry.MachineTarget, null, null, "Deep clean: deleting NVIDIA driver packages"));
        _appJournal.AppendsLeft = 1;   // the first note gets in, then the journal is busy

        var vm = DeepVm();
        vm.ResultText.ShouldContain("History");
        File.Exists(DcState).ShouldBeTrue();        // shown again next time
        File.Exists(portableFile).ShouldBeTrue();
        _journal.Entries.Count(e => e.BatchId == DcBatch).ShouldBe(1);

        _appJournal.AppendsLeft = null;
        DeepVm();
        File.Exists(DcState).ShouldBeFalse();
        File.Exists(portableFile).ShouldBeFalse();
        _journal.Entries.Where(e => e.BatchId == DcBatch).Select(e => e.Detail)
            .ShouldBe(["Deep clean: removing NVIDIA devices", "Deep clean: deleting NVIDIA driver packages"]);
    }

    [Fact]
    public void Finished_state_shows_result_once()
    {
        WriteDcState(DeepCleanStage.Done, "NVIDIA driver 621.47 is installed after a deep clean.");
        var vm = DeepVm();
        vm.ResultText.ShouldBe("NVIDIA driver 621.47 is installed after a deep clean.");
        vm.ResultIsSuccess.ShouldBeTrue();
        vm.DeepCleanBanner.ShouldBeNull();
        File.Exists(DcState).ShouldBeFalse();

        var again = DeepVm();
        again.ResultText.ShouldBe("");
    }

    [Fact]
    public void Failed_state_shows_error()
    {
        WriteDcState(DeepCleanStage.Failed, "NVIDIA's installer stopped with code 5.");
        var vm = DeepVm();
        vm.ResultIsError.ShouldBeTrue();
        vm.ResultText.ShouldContain("code 5");
        File.Exists(DcState).ShouldBeFalse();
    }

    [Fact]
    public void Portable_journal_is_merged_once_then_history_cleared()
    {
        WriteDcState(DeepCleanStage.Done, "done");
        var at = DateTimeOffset.UtcNow;
        var started = new JournalEntry(DcBatch, at, JournalKind.BatchStarted, null, JournalEntry.MachineTarget, null, null, "NVIDIA driver 621.47 (deep clean)");
        var note = new JournalEntry(DcBatch, at.AddSeconds(1), JournalKind.Note, null, JournalEntry.MachineTarget, null, null, "Deep clean: installing the driver");
        var done = new JournalEntry(DcBatch, at.AddSeconds(2), JournalKind.BatchCompleted, null, JournalEntry.MachineTarget, null, null, null);
        _journal.Append(started);   // the app journaled the start before the restart
        var portable = new FileJournal(Path.Combine(DcWork, DeepCleanServiceHost.PortableJournalName));
        portable.Append(started);
        portable.Append(note);
        portable.Append(done);
        // An NVIDIA profile change that the deep clean reset.
        var tweakBatch = Guid.NewGuid();
        _journal.Append(new JournalEntry(tweakBatch, at.AddDays(-1), JournalKind.BatchStarted, null, JournalEntry.MachineTarget, null, null, null));
        _journal.Append(new JournalEntry(tweakBatch, at.AddDays(-1), JournalKind.Before, "nvidia.0123456789.00a879cf", JournalEntry.MachineTarget, 0,
            new ApexRig.Core.Engine.NvidiaSnapshot("Base Profile", 0x00a879cf, 1), null));
        _journal.Append(new JournalEntry(tweakBatch, at.AddDays(-1), JournalKind.BatchCompleted, null, JournalEntry.MachineTarget, null, null, null));

        DeepVm(portable: true);

        _journal.Entries.Count(e => e.BatchId == DcBatch && e.Kind == JournalKind.BatchStarted).ShouldBe(1);
        _journal.Entries.ShouldContain(e => e.Detail == "Deep clean: installing the driver");
        _journal.Entries.ShouldContain(e => e.Kind == JournalKind.BatchCompleted && e.BatchId == DcBatch);
        File.Exists(Path.Combine(DcWork, DeepCleanServiceHost.PortableJournalName)).ShouldBeFalse();
        _journal.Entries.ShouldContain(e => e.Kind == JournalKind.BatchStarted && e.Detail == NvidiaHistory.ClearedDetail);
        JournalQueries.RevertibleBefores(_journal.Entries, "nvidia.0123456789.00a879cf").ShouldBeEmpty();
    }

    private sealed class DcBitLocker(Func<bool> on) : IBitLocker
    {
        public bool IsProtected(string drive) => on();
        public bool SuspendForRestarts(string drive, int count) => throw new InvalidOperationException("never suspended by the view model");
    }

    private sealed class DcSafeBoot(List<string> calls, Func<Exception?> clearThrows) : ISafeBoot
    {
        public bool IsSafeMode => false;
        public void EnableMinimal() => calls.Add("safeboot.enable");

        public void Clear()
        {
            calls.Add("safeboot.clear");
            if (clearThrows() is { } ex) throw ex;
        }
    }

    /// <summary>The app journal; can fail every append after the first <see cref="AppendsLeft"/>.</summary>
    private sealed class FlakyJournal(MemoryJournal inner) : IJournal
    {
        public int? AppendsLeft;

        public void Append(JournalEntry e)
        {
            if (AppendsLeft is 0) throw new IOException("journal.jsonl is in use by another process");
            if (AppendsLeft is { } n) AppendsLeft = n - 1;
            inner.Append(e);
        }

        public JournalReadResult ReadAll() => inner.ReadAll();
    }

    private sealed class DcService(List<string> calls) : IDeepCleanService
    {
        public void Register(string stagedExe, string statePath) => calls.Add("register");
        public void Unregister() => calls.Add("unregister");
    }

    private sealed class DcPlatform(List<string> calls) : IDeepCleanPlatform
    {
        public DeepCleanInventory Inventory(DeepCleanVendor vendor) => new([], [], [], [], []);
        public bool RemoveDevice(string id) => true;
        public bool DeleteDriver(string oemInf, DeepCleanVendor vendor) => true;
        public IReadOnlyList<string> RemoveLeftovers(DeepCleanPlan plan, DeepCleanVendor vendor) => [];
        public void Restart() => calls.Add("restart");
        public void DeleteOnReboot(string path) => calls.Add("deleteOnReboot");
    }

    private sealed class DcInstaller(List<string> calls) : IDriverInstaller
    {
        public string LogFolder => @"C:\ProgramData\NVIDIA";
        public Task<int> InstallAsync(string root, bool clean, CancellationToken ct) { calls.Add("install"); return Task.FromResult(0); }
        public IReadOnlyList<string> InstalledPackages() => [];
        public Task<bool> UninstallAsync(string package, CancellationToken ct) => Task.FromResult(true);
    }

    private sealed class DcSignature : INvidiaSignature
    {
        public bool IsSignedByNvidia(string file) => true;
    }

    private sealed class DcCaches : IShaderCaches
    {
        public CacheClearResult Clear(bool allUsers) => new(0, [], false);
    }

    // ---- fakes ----

    private sealed class FakeGpu : IGpuInfo
    {
        public NvidiaGpu? Gpu = new("NVIDIA GeForce RTX 5080 Laptop GPU", "591.47");
        public NvidiaGpu? Find() => Gpu;
    }

    private sealed class FakeCatalog : IDriverCatalog
    {
        public int? Pfid = 1074;
        public List<(string Gpu, DriverBranch Branch)> Queries { get; } = [];
        private string _gpu = "";

        public Task<int?> FindProductIdAsync(string gpuName, CancellationToken ct) { _gpu = gpuName; return Task.FromResult(Pfid); }

        public Task<IReadOnlyList<DriverRelease>> ReleasesAsync(int pfid, DriverBranch branch, CancellationToken ct)
        {
            Queries.Add((_gpu, branch));
            return Task.FromResult<IReadOnlyList<DriverRelease>>(
            [
                new("621.47", "Game Ready Driver", new Uri("https://us.download.nvidia.com/a.exe"), 900_000_000, new DateOnly(2026, 11, 20), branch),
                new("591.47", "Game Ready Driver", new Uri("https://us.download.nvidia.com/b.exe"), 850_000_000, new DateOnly(2026, 9, 1), branch),
            ]);
        }
    }

    private sealed class FakePipeline : IDriverBuildPipeline
    {
        public event Action<DriverStep, string>? Progress;
        public List<DriverPlan> Plans { get; } = [];
        public List<DriverPlan> FallbackPlans { get; } = [];
        public Queue<DriverResult> Results { get; } = new();
        public bool WaitForCancel;
        public Action<DriverPlan>? OnRun;

        public async Task<DriverResult> RunAsync(DriverPlan plan, CancellationToken ct)
        {
            Plans.Add(plan);
            OnRun?.Invoke(plan);
            return await Run(ct);
        }

        public async Task<DriverResult> RunFallbackAsync(DriverPlan plan, CancellationToken ct)
        {
            FallbackPlans.Add(plan);
            return await Run(ct);
        }

        private async Task<DriverResult> Run(CancellationToken ct)
        {
            Progress?.Invoke(DriverStep.CheckSpace, "Checking free space");
            Progress?.Invoke(DriverStep.Download, "Downloading");
            Progress?.Invoke(DriverStep.Download, "50%");
            if (WaitForCancel)
            {
                try { await Task.Delay(Timeout.Infinite, ct); }
                catch (OperationCanceledException)
                {
                    Progress?.Invoke(DriverStep.Cancelled, "Cancelled.");
                    return new DriverResult(false, false, false, "Cancelled. Your current driver hasn't been changed.", []);
                }
            }
            var r = Results.Count > 0 ? Results.Dequeue() : new DriverResult(true, false, false, "NVIDIA driver 621.47 is installed.", ["FrameViewSdk"]);
            if (r.RestorePointBlocked is not null) { Progress?.Invoke(DriverStep.RestorePoint, "Creating a restore point"); Progress?.Invoke(DriverStep.Failed, "No restore point"); return r; }
            Progress?.Invoke(DriverStep.Install, "Installing");
            Progress?.Invoke(r.Success ? DriverStep.Done : DriverStep.Failed, r.Message);
            return r;
        }
    }

    private sealed class FakeDisk : IDiskSpace
    {
        public Dictionary<string, long> Free { get; } = new(StringComparer.OrdinalIgnoreCase) { [@"C:\"] = 40 * GB, [@"E:\"] = 200 * GB };
        public long FreeBytes(string path) => Free.GetValueOrDefault(Path.GetPathRoot(path)!, 0);
        public IReadOnlyList<string> FixedDrives() => Free.Keys.ToList();
    }
}
