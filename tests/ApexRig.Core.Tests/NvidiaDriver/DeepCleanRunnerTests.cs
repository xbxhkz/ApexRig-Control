using ApexRig.Core.Journal;
using ApexRig.Core.NvidiaDriver;
using ApexRig.Core.NvidiaDriver.DeepClean;
using ApexRig.Core.Tests.Fakes;

namespace ApexRig.Core.Tests.NvidiaDriver;

public sealed class DeepCleanRunnerTests : IDisposable
{
    private readonly string _work = Path.Combine(Path.GetTempPath(), "apexrig-dcrun-" + Guid.NewGuid().ToString("N"));
    private readonly string _statePath;
    /// <summary>Everything that touched the PC, in order, from every fake.</summary>
    private readonly List<string> _calls = [];
    private readonly FakeSafeBoot _safeBoot;
    private readonly FakeService _service;
    private readonly FakePlatform _platform;
    private readonly FakeInstaller _installer;
    private readonly FakeSignature _signature = new();
    private readonly FakeCaches _caches;
    private readonly MemoryJournal _journal = new();
    private static readonly Guid Batch = Guid.Parse("6f9619ff-8b86-d011-b42d-00cf4fc964ff");

    public DeepCleanRunnerTests()
    {
        Directory.CreateDirectory(Path.Combine(_work, "extracted", "NVI2"));
        _statePath = Path.Combine(_work, DeepCleanStateFile.FileName);
        _safeBoot = new FakeSafeBoot(_calls);
        _service = new FakeService(_calls);
        _platform = new FakePlatform(_calls);
        _installer = new FakeInstaller(_calls);
        _caches = new FakeCaches(_calls);
    }

    public void Dispose()
    {
        if (Directory.Exists(_work)) Directory.Delete(_work, true);
    }

    private string StagedExe => Path.Combine(_work, "ApexRig-Control.exe");

    private DeepCleanRunner Runner(string? installedExe = null, IJournal? journal = null) =>
        new(_safeBoot, _service, _platform, [new NvidiaFinish(_installer, _signature, _caches, journal ?? _journal, TimeProvider.System)],
            journal ?? _journal, TimeProvider.System, installedExe);

    private void WriteState(DeepCleanStage stage, string? stagedExe = null) =>
        DeepCleanStateFile.Write(_statePath, new DeepCleanState(1, Batch, "621.47", ["Display.Driver"], _work,
            Path.Combine(_work, "extracted"), stagedExe ?? StagedExe, stage, false, null, [], DateTimeOffset.UtcNow));

    private DeepCleanState State() => DeepCleanStateFile.Read(_statePath, out var error, StagedExe)
                                      ?? throw new InvalidOperationException(error);

    private Task Run(string? installedExe = null) => Runner(installedExe).RunAsync(_statePath, TestContext.Current.CancellationToken);

    private IEnumerable<JournalEntry> Notes => _journal.Entries.Where(e => e.Kind == JournalKind.Note);

    private int IndexOf(string call) => _calls.IndexOf(call);

    [Fact]
    public async Task Safe_mode_stage_clears_safeboot_first()
    {
        _safeBoot.IsSafeMode = true;
        WriteState(DeepCleanStage.Staged);

        await Run();

        _calls[0].ShouldBe("safeboot.clear");
        _calls.ShouldNotContain("safeboot.enable");
        _safeBoot.ReadBeforeClear.ShouldBeFalse();
        // A fresh inventory before each step: what an earlier step removed (or renumbered) is never acted on stale.
        _calls.ShouldBe(["safeboot.clear", "inventory", "uninstall Display.NvApp", "uninstall Display.Driver",
            "inventory", @"device.remove PCI\VEN_10DE&DEV_2C19\1", "inventory", "driver.delete oem5.inf", "inventory", "leftovers", "restart"]);
        State().Stage.ShouldBe(DeepCleanStage.Installing);   // the normal boot that follows installs
        _calls.ShouldNotContain("service.unregister");      // the service runs again after the restart
        Notes.ShouldAllBe(n => n.BatchId == Batch && n.TweakId == null);
        Notes.Count().ShouldBeGreaterThanOrEqualTo(5);        // one before each step
    }

    [Fact]
    public async Task Safe_mode_never_runs_anything_when_safeboot_cannot_be_cleared()
    {
        _safeBoot.IsSafeMode = true;
        _safeBoot.ClearThrows = true;
        WriteState(DeepCleanStage.Staged);

        await Run();

        _calls.ShouldBe(["safeboot.clear"]);                 // no removal, no restart into another Safe Mode boot
        var s = State();
        s.Stage.ShouldBe(DeepCleanStage.Staged);
        s.Message.ShouldNotBeNull();
        s.Message.ShouldContain("bcdedit /deletevalue {current} safeboot");
    }

    public static TheoryData<DeepCleanStage> Unfinished =>
    [
        DeepCleanStage.Staged, DeepCleanStage.SafeModeStarted, DeepCleanStage.PackagesRemoved, DeepCleanStage.DevicesRemoved,
        DeepCleanStage.DriverStoreCleaned, DeepCleanStage.LeftoversRemoved, DeepCleanStage.Installing,
    ];

    [Theory]
    [MemberData(nameof(Unfinished))]
    public async Task Resumes_from_every_stage_without_safe_mode(DeepCleanStage stage)
    {
        WriteState(stage);

        await Run();

        _calls.ShouldNotContain("safeboot.enable");
        _calls.ShouldNotContain("restart");
        State().Stage.ShouldBe(DeepCleanStage.Done);
        // Only the steps after the recorded stage run again.
        (IndexOf("uninstall Display.Driver") >= 0).ShouldBe(stage <= DeepCleanStage.SafeModeStarted);
        (IndexOf(@"device.remove PCI\VEN_10DE&DEV_2C19\1") >= 0).ShouldBe(stage <= DeepCleanStage.PackagesRemoved);
        (IndexOf("driver.delete oem5.inf") >= 0).ShouldBe(stage <= DeepCleanStage.DevicesRemoved);
        (IndexOf("leftovers") >= 0).ShouldBe(stage <= DeepCleanStage.DriverStoreCleaned);
        // Install stage, in this order.
        var install = IndexOf("install clean");
        install.ShouldBeGreaterThan(-1);
        IndexOf("caches all").ShouldBeGreaterThan(install);
        IndexOf("service.unregister").ShouldBeGreaterThan(IndexOf("caches all"));
        _calls[^1].ShouldBe("deleteOnReboot " + StagedExe);
        Notes.ShouldContain(n => n.Detail!.Contains("(deep clean; "));
        _journal.Entries[^1].Kind.ShouldBe(JournalKind.BatchCompleted);
    }

    [Fact]
    public async Task Power_cut_mid_step_resumes_in_normal_windows()
    {
        _safeBoot.IsSafeMode = true;
        _platform.PowerCutOnDriverDelete = true;
        WriteState(DeepCleanStage.Staged);

        await Run();   // the "power cut" ends the run part-way through deleting the driver packages

        State().Stage.ShouldBe(DeepCleanStage.DevicesRemoved);
        _calls.ShouldNotContain("restart");

        _calls.Clear();
        _safeBoot.IsSafeMode = false;   // safeboot was cleared first, so the next boot is normal Windows
        _platform.PowerCutOnDriverDelete = false;
        await Run();

        _calls.ShouldNotContain("safeboot.enable");
        _calls.ShouldContain("driver.delete oem5.inf");      // the interrupted step runs again
        _calls.ShouldNotContain(@"device.remove PCI\VEN_10DE&DEV_2C19\1");
        State().Stage.ShouldBe(DeepCleanStage.Done);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Bad_state_cleans_up_and_stops(bool cleanupThrows)
    {
        _safeBoot.IsSafeMode = true;
        _safeBoot.ClearThrows = _service.UnregisterThrows = cleanupThrows;
        File.WriteAllText(_statePath, """{ "Version": 1, "Extra": true }""");
        var log = new List<string>();
        var runner = Runner();
        runner.Diagnostic += log.Add;

        await runner.RunAsync(_statePath, TestContext.Current.CancellationToken);

        _calls.ShouldBe(["safeboot.clear", "service.unregister"]);
        _journal.Entries.ShouldBeEmpty();
        log.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task Missing_state_cleans_up_and_stops()
    {
        await Run();

        _calls.ShouldBe(["safeboot.clear", "service.unregister"]);
    }

    [Fact]
    public async Task Install_failure_reports_basic_display()
    {
        _installer.ExitCode = 2;
        WriteState(DeepCleanStage.Installing);

        await Run();

        var s = State();
        s.Stage.ShouldBe(DeepCleanStage.Failed);
        s.Message.ShouldNotBeNull();
        s.Message.ShouldContain("basic display driver");
        s.Message.ShouldContain(_installer.LogFolder);
        _calls.ShouldContain("service.unregister");
        _calls.ShouldContain("install clean");
        _calls.ShouldContain("install");                      // -clean refused: tried once more without it
        _calls.ShouldNotContain("caches all");
        var note = Notes.ShouldHaveSingleItem();
        note.Detail!.ShouldContain("(deep clean; ");
        note.Detail!.ShouldContain("basic display driver");
        _calls[^1].ShouldBe("deleteOnReboot " + StagedExe);
    }

    [Fact]
    public async Task Clean_refused_then_plain_install_succeeds()
    {
        _installer.ExitCodes.Enqueue(2);
        _installer.ExitCodes.Enqueue(0);
        WriteState(DeepCleanStage.Installing);

        await Run();

        State().Stage.ShouldBe(DeepCleanStage.Done);
        _calls.ShouldContain("install clean");
        _calls.ShouldContain("install");
    }

    [Theory]
    [InlineData("setup.exe")]
    [InlineData("NVI2.dll")]
    public async Task Reverify_failure_installs_nothing(string rejected)
    {
        _signature.Rejected.Add(rejected);
        WriteState(DeepCleanStage.Installing);

        await Run();

        _calls.ShouldNotContain(c => c.StartsWith("install", StringComparison.Ordinal));
        var s = State();
        s.Stage.ShouldBe(DeepCleanStage.Failed);
        s.Message!.ShouldContain(rejected);
        s.Message!.ShouldContain("basic display driver");
        _calls.ShouldContain("service.unregister");
    }

    [Fact]
    public async Task Removal_failures_listed_in_result()
    {
        _installer.FailUninstall.Add("Display.NvApp");
        _platform.FailDevices = true;
        _platform.FailDrivers = true;
        _platform.Locked.Add(@"C:\ProgramData\NVIDIA Corporation\Drs\nvdrsdb0.bin");
        WriteState(DeepCleanStage.Staged);

        await Run();

        var s = State();
        s.Stage.ShouldBe(DeepCleanStage.Done);
        s.NotRemoved.ShouldContain(n => n.Contains("Display.NvApp"));
        s.NotRemoved.ShouldContain(n => n.Contains(@"PCI\VEN_10DE&DEV_2C19\1"));
        s.NotRemoved.ShouldContain(n => n.Contains("oem5.inf"));
        s.NotRemoved.ShouldContain(@"C:\ProgramData\NVIDIA Corporation\Drs\nvdrsdb0.bin");
        s.Message!.ShouldContain("oem5.inf");
        _calls.ShouldContain("install clean");                // removal failures never block the install
    }

    [Fact]
    public async Task A_step_that_throws_is_reported_and_the_rest_still_run()
    {
        _platform.ThrowOnDriverDelete = true;
        WriteState(DeepCleanStage.Staged);

        await Run();

        var s = State();
        s.Stage.ShouldBe(DeepCleanStage.Done);
        s.NotRemoved.ShouldContain(n => n.Contains("driver store broke"));
        _calls.ShouldContain("leftovers");
    }

    [Fact]
    public async Task Install_clears_every_profile_and_history()
    {
        var before = Guid.NewGuid();
        _journal.Append(new JournalEntry(before, DateTimeOffset.UtcNow, JournalKind.BatchStarted, null, JournalEntry.MachineTarget, null, null, null));
        _journal.Append(new JournalEntry(before, DateTimeOffset.UtcNow, JournalKind.Before, "nvidia.1.2", JournalEntry.MachineTarget, 0,
            new ApexRig.Core.Engine.NvidiaSnapshot("Base Profile", 2, 1), null));
        _journal.Append(new JournalEntry(before, DateTimeOffset.UtcNow, JournalKind.BatchCompleted, null, JournalEntry.MachineTarget, null, null, null));
        WriteState(DeepCleanStage.Installing);

        await Run();

        _caches.Calls.ShouldBe([true]);
        JournalQueries.RevertibleBefores(_journal.Entries, "nvidia.1.2").ShouldBeEmpty();
        var note = Notes.ShouldHaveSingleItem();
        note.Detail!.ShouldContain("NVIDIA driver 621.47 installed (deep clean; ");
        note.BatchId.ShouldBe(Batch);
    }

    [Theory]
    [InlineData(DeepCleanStage.Done)]
    [InlineData(DeepCleanStage.Failed)]
    public async Task Finished_state_only_finishes_cleanup(DeepCleanStage stage)
    {
        WriteState(stage);

        await Run();

        _calls.ShouldBe(["safeboot.clear", "service.unregister", "deleteOnReboot " + StagedExe]);
        State().Stage.ShouldBe(stage);
        _journal.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task Installed_exe_is_never_deleted()
    {
        var installed = Path.Combine(Path.GetTempPath(), "ApexRig-Control-installed", "ApexRig-Control.exe");
        WriteState(DeepCleanStage.Installing, installed);

        await Runner(installed).RunAsync(_statePath, TestContext.Current.CancellationToken);

        _calls.ShouldNotContain(c => c.StartsWith("deleteOnReboot", StringComparison.Ordinal));
        DeepCleanStateFile.Read(_statePath, out _, installed)!.Stage.ShouldBe(DeepCleanStage.Done);
    }

    [Fact]
    public async Task Safe_mode_failure_still_restarts_into_normal_windows()
    {
        _safeBoot.IsSafeMode = true;
        WriteState(DeepCleanStage.DriverStoreCleaned);
        FileStream? held = null;
        _platform.OnLeftovers = () => held = new FileStream(_statePath, FileMode.Open, FileAccess.Read, FileShare.None);   // the next state write fails
        try
        {
            await Run();
        }
        finally { held?.Dispose(); }

        _calls.ShouldBe(["safeboot.clear", "inventory", "leftovers", "restart"]);   // never left sitting in Safe Mode
        _calls.ShouldNotContain("service.unregister");                              // resumes after the restart
    }

    [Fact]
    public async Task Unreadable_safe_mode_is_treated_as_safe_mode()
    {
        _safeBoot.ReadThrows = true;
        WriteState(DeepCleanStage.DriverStoreCleaned);

        await Run();

        _calls.ShouldBe(["safeboot.clear", "inventory", "leftovers", "restart"]);   // never installs while unsure
        _safeBoot.ReadBeforeClear.ShouldBeFalse();
    }

    [Fact]
    public async Task Stale_driver_number_is_never_deleted()
    {
        // NVIDIA's uninstallers free oem5.inf, and Windows reuses the number for someone else's package.
        _platform.InventoryAt = n => n == 1 ? null : new DeepCleanInventory([], [], [new StoreDriver("oem5.inf", "Intel Corporation", "Display",
            "CN=Intel, O=Intel Corporation")], [], []);
        WriteState(DeepCleanStage.Staged);

        await Run();

        _calls.ShouldContain("uninstall Display.Driver");
        _calls.ShouldNotContain("driver.delete oem5.inf");
        State().Stage.ShouldBe(DeepCleanStage.Done);
    }

    [Fact]
    public async Task Journal_failure_in_normal_windows_never_rethrows()
    {
        WriteState(DeepCleanStage.Staged);

        await Runner(journal: new ThrowingJournal()).RunAsync(_statePath, TestContext.Current.CancellationToken);   // must not throw

        State().Stage.ShouldBe(DeepCleanStage.Done);   // the state file is the source of truth; Notes are best effort
        _calls.ShouldContain("install clean");
        _calls.ShouldContain("service.unregister");
        _calls[^1].ShouldBe("deleteOnReboot " + StagedExe);
    }

    [Fact]
    public async Task Installer_throwing_records_failed_and_cleans_up()
    {
        _installer.Throw = new InvalidOperationException("setup.exe vanished");
        WriteState(DeepCleanStage.Installing);

        await Run();   // must not throw

        var s = State();
        s.Stage.ShouldBe(DeepCleanStage.Failed);
        s.Message!.ShouldContain("setup.exe vanished");
        s.Message!.ShouldContain("basic display driver");
        _calls.ShouldContain("service.unregister");             // never re-runs NVIDIA's installer at every boot
        _calls[^1].ShouldBe("deleteOnReboot " + StagedExe);
    }

    [Fact]
    public async Task State_write_failure_in_normal_windows_still_removes_the_service()
    {
        FileStream? held = null;
        _installer.OnInstall = () => held = new FileStream(_statePath, FileMode.Open, FileAccess.Read, FileShare.None);
        WriteState(DeepCleanStage.Installing);
        try
        {
            await Run();   // must not throw
        }
        finally { held?.Dispose(); }

        _calls.ShouldContain("service.unregister");
        _calls.ShouldNotContain("safeboot.enable");
    }

    [Fact]
    public async Task Safe_mode_with_install_stage_waits_for_normal_windows()
    {
        _safeBoot.IsSafeMode = true;
        WriteState(DeepCleanStage.Installing);

        await Run();

        _calls.ShouldBe(["safeboot.clear"]);
        State().Stage.ShouldBe(DeepCleanStage.Installing);
    }

    // ---- fakes ----

    private sealed class FakeSafeBoot(List<string> calls) : ISafeBoot
    {
        private bool _safeMode, _cleared;
        public bool ClearThrows, ReadThrows, ReadBeforeClear;

        public bool IsSafeMode
        {
            get
            {
                if (!_cleared) ReadBeforeClear = true;
                if (ReadThrows) throw new InvalidOperationException("registry unreadable");
                return _safeMode;
            }
            set => _safeMode = value;
        }

        public void EnableMinimal() => calls.Add("safeboot.enable");

        public void Clear()
        {
            calls.Add("safeboot.clear");
            _cleared = true;
            if (ClearThrows) throw new InvalidOperationException("bcdedit failed");
        }
    }

    private sealed class FakeService(List<string> calls) : IDeepCleanService
    {
        public bool UnregisterThrows;
        public void Register(string stagedExe, string statePath) => calls.Add("service.register");

        public void Unregister()
        {
            calls.Add("service.unregister");
            if (UnregisterThrows) throw new InvalidOperationException("SCM refused");
        }
    }

    private sealed class FakePlatform(List<string> calls) : IDeepCleanPlatform
    {
        public bool FailDevices, FailDrivers, PowerCutOnDriverDelete, ThrowOnDriverDelete;
        public Action? OnLeftovers;
        /// <summary>Inventory for the n-th call (1-based); null = the default one.</summary>
        public Func<int, DeepCleanInventory?>? InventoryAt;
        private int _inventories;
        public List<string> Locked { get; } = [];

        public DeepCleanInventory Inventory(DeepCleanVendor vendor)
        {
            calls.Add("inventory");
            if (InventoryAt?.Invoke(++_inventories) is { } custom) return custom;
            return new DeepCleanInventory(["Display.Driver", "Display.NvApp"],
                [new PnpDevice(@"PCI\VEN_10DE&DEV_2C19\1", "Display"), new PnpDevice(@"PCI\VEN_8086&DEV_1\1", "Display")],
                [new StoreDriver("oem5.inf", "NVIDIA", "Display", "CN=NVIDIA Corporation, O=NVIDIA Corporation, C=US"),
                 new StoreDriver("oem6.inf", "Intel Corporation", "Display", "CN=Intel, O=Intel Corporation")],
                ["NvContainerLocalSystem"], []);
        }

        public bool RemoveDevice(string id)
        {
            calls.Add("device.remove " + id);
            return !FailDevices;
        }

        public bool DeleteDriver(string oemInf, DeepCleanVendor vendor)
        {
            calls.Add("driver.delete " + oemInf);
            if (PowerCutOnDriverDelete) throw new OperationCanceledException("power cut");
            if (ThrowOnDriverDelete) throw new InvalidOperationException("driver store broke");
            return !FailDrivers;
        }

        public IReadOnlyList<string> RemoveLeftovers(DeepCleanPlan plan, DeepCleanVendor vendor)
        {
            calls.Add("leftovers");
            OnLeftovers?.Invoke();
            return Locked.ToList();
        }

        public void Restart() => calls.Add("restart");
        public void DeleteOnReboot(string path) => calls.Add("deleteOnReboot " + path);
    }

    private sealed class FakeInstaller(List<string> calls) : IDriverInstaller
    {
        public int ExitCode;
        public Queue<int> ExitCodes { get; } = new();
        public HashSet<string> FailUninstall { get; } = [];
        public Exception? Throw;
        public Action? OnInstall;
        public string LogFolder => @"C:\ProgramData\NVIDIA";

        public Task<int> InstallAsync(string root, bool clean, CancellationToken ct)
        {
            calls.Add(clean ? "install clean" : "install");
            OnInstall?.Invoke();
            if (Throw is not null) throw Throw;
            return Task.FromResult(ExitCodes.Count > 0 ? ExitCodes.Dequeue() : ExitCode);
        }

        public IReadOnlyList<string> InstalledPackages() => ["Display.Driver", "Display.NvApp"];

        public Task<bool> UninstallAsync(string package, CancellationToken ct)
        {
            calls.Add("uninstall " + package);
            return Task.FromResult(!FailUninstall.Contains(package));
        }
    }

    private sealed class ThrowingJournal : IJournal
    {
        public void Append(JournalEntry e) => throw new IOException("journal.jsonl is in use by another process");
        public JournalReadResult ReadAll() => throw new IOException("journal.jsonl is in use by another process");
    }

    private sealed class FakeSignature : INvidiaSignature
    {
        public HashSet<string> Rejected { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool IsSignedByNvidia(string file) => !Rejected.Contains(Path.GetFileName(file));
    }

    private sealed class FakeCaches(List<string> calls) : IShaderCaches
    {
        public List<bool> Calls { get; } = [];

        public CacheClearResult Clear(bool allUsers)
        {
            Calls.Add(allUsers);
            calls.Add(allUsers ? "caches all" : "caches user");
            return new CacheClearResult(1, [], false);
        }
    }
}
