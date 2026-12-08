using ApexRig.Core.Catalog;
using ApexRig.Core.Platform;
using ApexRig.Core.Journal;
using ApexRig.Core.NvidiaDriver;
using ApexRig.Core.NvidiaDriver.DeepClean;
using ApexRig.Core.Tests.Fakes;

namespace ApexRig.Core.Tests.NvidiaDriver;

public sealed class DeepCleanPreflightTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "apexrig-dcpre-" + Guid.NewGuid().ToString("N"));
    private readonly string _work;
    private readonly string _appExe;
    /// <summary>Everything that touched the PC, in order, from every fake.</summary>
    private readonly List<string> _calls = [];
    private readonly FakeConditions _conditions = new();
    private readonly FakePending _pending = new();
    private readonly FakeBitLocker _bitLocker;
    private readonly FakeSafeBoot _safeBoot;
    private readonly FakeService _service;
    private readonly FakePlatform _platform;
    private readonly RecordingJournal _journal;

    private static readonly DriverRelease Release =
        new("621.47", "GeForce Game Ready Driver", new Uri("https://us.download.nvidia.com/x/621.47.exe"), 900_000_000, null, DriverBranch.GameReady);

    public DeepCleanPreflightTests()
    {
        _work = Path.Combine(_root, "ApexRig-NvidiaDriver", "621.47");
        Directory.CreateDirectory(Path.Combine(_work, "extracted"));
        var app = Path.Combine(_root, "app");
        Directory.CreateDirectory(app);
        _appExe = Path.Combine(app, "ApexRig-Control.exe");
        File.WriteAllText(_appExe, "MZ fake exe");
        _bitLocker = new FakeBitLocker(_calls);
        _safeBoot = new FakeSafeBoot(_calls);
        _service = new FakeService(_calls);
        _platform = new FakePlatform(_calls);
        _journal = new RecordingJournal(_calls);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private DeepCleanPreflight Preflight() =>
        new(_conditions, _pending, _bitLocker, _safeBoot, _service, _platform, _journal, d => _calls.Add("secure " + d));

    private DriverPlan Plan() => new(Release, new HashSet<string>(["Display.Driver", "Display.NvApp.NvCPL"]), _work,
        RestorePointChoice.Default, DriverInstallType.Clean, DeepClean: true);

    private string Extracted => Path.Combine(_work, "extracted");
    private string StatePath => Path.Combine(_work, DeepCleanStateFile.FileName);
    private string StagedCopy => Path.Combine(_work, "ApexRig-Control.exe");

    private DeepCleanState? Launch(bool portable = true, bool agree = true) =>
        Preflight().Launch(Plan(), Extracted, () => { _calls.Add("ask bitlocker"); return agree; }, _appExe, portable);

    [Fact]
    public void Refused_on_battery()
    {
        _conditions.Set(KnownConditions.OnBattery, true);
        Preflight().Check().ShouldBe(PreflightRefusal.OnBattery);
        DeepCleanPreflight.Describe(PreflightRefusal.OnBattery).ShouldContain("battery");
        _calls.ShouldBeEmpty();
    }

    [Fact]
    public void Refused_with_pending_restart()
    {
        _pending.Pending = true;
        Preflight().Check().ShouldBe(PreflightRefusal.RestartPending);
        DeepCleanPreflight.Describe(PreflightRefusal.RestartPending).ShouldContain("restart");
        _calls.ShouldBeEmpty();
    }

    [Fact]
    public void Plugged_in_without_pending_restart_is_fine() => Preflight().Check().ShouldBe(PreflightRefusal.None);

    [Fact]
    public void Bitlocker_declined_cancels_before_any_change()
    {
        _bitLocker.Protected = true;
        var state = Launch(agree: false);

        state.ShouldBeNull();
        _calls.ShouldBe(["ask bitlocker"]);
        File.Exists(StatePath).ShouldBeFalse();
        File.Exists(StagedCopy).ShouldBeFalse();
        _journal.Entries.ShouldBeEmpty();
        DeepCleanPreflight.Describe(PreflightRefusal.BitLockerDeclined).ShouldContain("BitLocker");
    }

    [Fact]
    public void Unprotected_drive_is_never_asked_about_bitlocker()
    {
        Launch().ShouldNotBeNull().BitLockerSuspended.ShouldBeFalse();
        _calls.ShouldNotContain("ask bitlocker");
        _calls.ShouldNotContain(c => c.StartsWith("bitlocker.suspend", StringComparison.Ordinal));
    }

    [Fact]
    public void Bitlocker_that_cannot_be_suspended_changes_nothing()
    {
        _bitLocker.Protected = true;
        _bitLocker.SuspendWorks = false;
        Should.Throw<InvalidOperationException>(() => Launch()).Message.ShouldContain("BitLocker");
        _calls.ShouldBe(["ask bitlocker", "bitlocker.suspend C: 2"]);
        File.Exists(StatePath).ShouldBeFalse();
    }

    [Fact]
    public void Launch_order_is_stage_register_safeboot_restart()
    {
        _bitLocker.Protected = true;
        _service.OnRegister = (exe, state) =>
        {
            // Staged before the service points at it.
            File.Exists(exe).ShouldBeTrue();
            DeepCleanStateFile.Read(state, out var error).ShouldNotBeNull(error).Stage.ShouldBe(DeepCleanStage.Staged);
        };

        var s = Launch().ShouldNotBeNull();

        _calls.ShouldBe([
            "ask bitlocker", "bitlocker.suspend C: 2", "secure " + _work, "service.register", "safeboot.enable",
            "journal BatchStarted", "journal Note", "restart",
        ]);
        _service.Registered.ShouldBe((StagedCopy, StatePath));
        File.ReadAllText(StagedCopy).ShouldBe("MZ fake exe");

        var saved = DeepCleanStateFile.Read(StatePath, out var error).ShouldNotBeNull(error);
        (saved.BatchId, saved.Stage, saved.StagedExe, saved.ExtractedPath, saved.BitLockerSuspended)
            .ShouldBe((s.BatchId, s.Stage, s.StagedExe, s.ExtractedPath, s.BitLockerSuspended));
        s.Stage.ShouldBe(DeepCleanStage.Staged);
        s.ReleaseVersion.ShouldBe("621.47");
        s.Keep.ShouldBe(["Display.Driver", "Display.NvApp.NvCPL"]);
        s.WorkFolder.ShouldBe(_work);
        s.ExtractedPath.ShouldBe(Extracted);
        s.StagedExe.ShouldBe(StagedCopy);
        s.BitLockerSuspended.ShouldBeTrue();
        s.BatchId.ShouldNotBe(Guid.Empty);
        _journal.Entries.ShouldAllBe(e => e.BatchId == s.BatchId);
        _journal.Entries[0].Detail.ShouldBe("NVIDIA driver 621.47 (deep clean)");
    }

    [Fact]
    public void Installed_exe_is_used_in_place()
    {
        var s = Launch(portable: false).ShouldNotBeNull();
        s.StagedExe.ShouldBe(_appExe);
        File.Exists(StagedCopy).ShouldBeFalse();
        _service.Registered.ShouldBe((_appExe, StatePath));
        DeepCleanStateFile.Read(StatePath, out var error, installedExe: _appExe).ShouldNotBeNull(error);
    }

    [Fact]
    public void Portable_copy_that_is_not_single_file_is_refused_before_any_change()
    {
        _bitLocker.Protected = true;
        File.WriteAllText(Path.ChangeExtension(_appExe, ".dll"), "framework-dependent build");
        Should.Throw<InvalidOperationException>(() => Launch()).Message.ShouldContain("single-file");
        _calls.ShouldBeEmpty();
        File.Exists(StatePath).ShouldBeFalse();
    }

    [Theory]
    [InlineData("service.register")]
    [InlineData("safeboot.enable")]
    [InlineData("journal BatchStarted")]
    [InlineData("restart")]
    public void Register_failure_undoes_safeboot(string failing)
    {
        _service.Throw = _safeBoot.Throw = _platform.Throw = _journal.Throw = failing;

        Should.Throw<Exception>(() => Launch());

        // Whatever failed from Register on: the service and Safe Mode are both undone, nothing is left to resume.
        _calls.ShouldContain("service.unregister");
        _calls.ShouldContain("safeboot.clear");
        _calls.IndexOf("safeboot.clear").ShouldBeGreaterThan(_calls.IndexOf(failing));
        _safeBoot.On.ShouldBeFalse();
        _service.IsRegistered.ShouldBeFalse();
        File.Exists(StatePath).ShouldBeFalse();
        File.Exists(StagedCopy).ShouldBeFalse();
        if (failing != "restart") _calls.ShouldNotContain("restart");
    }

    [Theory]
    [InlineData("safeboot.enable")]
    [InlineData("journal BatchStarted")]
    [InlineData("restart")]
    public void Safe_mode_that_cannot_be_cleared_keeps_the_service_and_state(string failing)
    {
        // Safe Mode stays on for the next boot: the service (whose first action is switching it off) and its state must
        // stay too, or the PC would keep starting in Safe Mode with nothing to get it out and no banner.
        _safeBoot.Throw = _platform.Throw = _journal.Throw = failing;
        _safeBoot.ClearThrows = true;
        var ex = Should.Throw<InvalidOperationException>(() => Launch());

        ex.Message.ShouldContain("bcdedit /deletevalue {current} safeboot");
        ex.Message.ShouldContain("Abandon");
        _calls.ShouldNotContain("service.unregister");
        _calls.IndexOf("safeboot.clear").ShouldBeGreaterThan(_calls.IndexOf(failing));
        _service.IsRegistered.ShouldBeTrue();
        File.Exists(StatePath).ShouldBeTrue();
        File.Exists(StagedCopy).ShouldBeTrue();
    }

    [Fact]
    public void Service_that_cannot_be_removed_keeps_the_state()
    {
        // Safe Mode is off, but the auto-start service stays: its state must stay too, so the banner offers Abandon.
        _platform.Throw = "restart";
        _service.UnregisterThrows = true;
        var ex = Should.Throw<InvalidOperationException>(() => Launch());

        ex.Message.ShouldContain("Abandon");
        _safeBoot.On.ShouldBeFalse();
        _service.IsRegistered.ShouldBeTrue();
        File.Exists(StatePath).ShouldBeTrue();
        File.Exists(StagedCopy).ShouldBeTrue();
    }

    [Fact]
    public void Undo_clears_safe_mode_before_removing_the_service()
    {
        _platform.Throw = "restart";
        Should.Throw<InvalidOperationException>(() => Launch());
        _calls.IndexOf("safeboot.clear").ShouldBeLessThan(_calls.IndexOf("service.unregister"));
    }

    [Fact]
    public void Register_failure_before_safe_mode_was_touched_still_removes_everything()
    {
        _service.Throw = "service.register";
        _safeBoot.ClearThrows = true;   // Safe Mode was never switched on by this run
        Should.Throw<InvalidOperationException>(() => Launch());
        _calls.ShouldContain("service.unregister");
        _service.IsRegistered.ShouldBeFalse();
        File.Exists(StatePath).ShouldBeFalse();
    }

    [Fact]
    public void Deep_clean_is_off_in_this_build() => DeepCleanPreflight.EnabledInBuild.ShouldBeFalse();

    // ---- fakes ----

    private sealed class FakePending : IPendingRestart
    {
        public bool Pending;
        public bool IsPending() => Pending;
    }

    private sealed class FakeBitLocker(List<string> calls) : IBitLocker
    {
        public bool Protected;
        public bool SuspendWorks = true;
        public bool IsProtected(string drive) => Protected;

        public bool SuspendForRestarts(string drive, int count)
        {
            calls.Add($"bitlocker.suspend {drive} {count}");
            return SuspendWorks;
        }
    }

    private sealed class FakeSafeBoot(List<string> calls) : ISafeBoot
    {
        public string? Throw;
        public bool ClearThrows;
        public bool On { get; private set; }
        public bool IsSafeMode => false;

        public void EnableMinimal()
        {
            calls.Add("safeboot.enable");
            On = true;
            if (Throw == "safeboot.enable") throw new InvalidOperationException("bcdedit failed");
        }

        public void Clear()
        {
            calls.Add("safeboot.clear");
            if (ClearThrows) throw new InvalidOperationException("bcdedit failed");
            On = false;
        }
    }

    private sealed class FakeService(List<string> calls) : IDeepCleanService
    {
        public string? Throw;
        public bool UnregisterThrows;
        public Action<string, string>? OnRegister;
        public (string Exe, string State)? Registered { get; private set; }
        public bool IsRegistered { get; private set; }

        public void Register(string stagedExe, string statePath)
        {
            calls.Add("service.register");
            OnRegister?.Invoke(stagedExe, statePath);
            IsRegistered = true;   // a failure may leave it half-registered
            Registered = (stagedExe, statePath);
            if (Throw == "service.register") throw new InvalidOperationException("Couldn't create the deep-clean service");
        }

        public void Unregister()
        {
            calls.Add("service.unregister");
            if (UnregisterThrows) throw new InvalidOperationException("Couldn't delete the deep-clean service");
            IsRegistered = false;
        }
    }

    private sealed class FakePlatform(List<string> calls) : IDeepCleanPlatform
    {
        public string? Throw;
        public DeepCleanInventory Inventory(DeepCleanVendor vendor) => throw new InvalidOperationException("not used by the preflight");
        public bool RemoveDevice(string id) => throw new InvalidOperationException("not used by the preflight");
        public bool DeleteDriver(string oemInf, DeepCleanVendor vendor) => throw new InvalidOperationException("not used by the preflight");
        public IReadOnlyList<string> RemoveLeftovers(DeepCleanPlan plan, DeepCleanVendor vendor) => throw new InvalidOperationException("not used by the preflight");

        public void Restart()
        {
            calls.Add("restart");
            if (Throw == "restart") throw new InvalidOperationException("shutdown failed");
        }

        public void DeleteOnReboot(string path) => throw new InvalidOperationException("not used by the preflight");
    }

    private sealed class RecordingJournal(List<string> calls) : IJournal
    {
        public string? Throw;
        public List<JournalEntry> Entries { get; } = [];

        public void Append(JournalEntry e)
        {
            calls.Add("journal " + e.Kind);
            if (Throw == "journal " + e.Kind) throw new IOException("journal.jsonl is in use");
            Entries.Add(e);
        }

        public JournalReadResult ReadAll() => new(Entries.ToList(), 0);
    }
}
