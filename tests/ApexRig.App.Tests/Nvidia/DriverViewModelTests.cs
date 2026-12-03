using ApexRig.App.Nvidia;
using ApexRig.App.Tests.Apply;
using ApexRig.App.Tests.Presets;
using ApexRig.Core.Catalog;
using ApexRig.Core.NvidiaDriver;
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

    public void Dispose() => _w.Dispose();

    private DriverViewModel Vm() => new(_w.State, _gpu, _catalog, _pipeline, _devices, _w.Conditions, _disk, _w.Settings, _dialogs, _files);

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

        public async Task<DriverResult> RunAsync(DriverPlan plan, CancellationToken ct)
        {
            Plans.Add(plan);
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
