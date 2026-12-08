using ApexRig.Core.Engine;
using ApexRig.Core.Journal;
using ApexRig.Core.NvidiaDriver;
using ApexRig.Core.NvidiaDriver.DeepClean;
using ApexRig.Core.Platform;
using ApexRig.Core.Tests.Fakes;

namespace ApexRig.Core.Tests.NvidiaDriver;

public sealed class DriverBuildPipelineTests : IDisposable
{
    private const long GB = 1024L * 1024 * 1024;
    private readonly string _work = Path.Combine(Path.GetTempPath(), "apexrig-pipe-" + Guid.NewGuid().ToString("N"));
    private readonly FakeDownloader _download = new();
    private readonly FakeSignature _signature = new();
    private readonly FakeExtractor _extract = new();
    private readonly FakeInstaller _installer = new();
    private readonly FakeDisk _disk = new() { Free = 20 * GB };
    private readonly FakeRestorePoints _restore = new();
    private readonly MemoryJournal _journal = new();
    private readonly FakeCaches _caches = new();
    private readonly FakeDefaults _defaults = new();
    private readonly FakeNvidia _nvidia = new();
    private readonly List<string> _secured = [];
    private readonly List<DriverStep> _steps = [];
    private readonly DriverBuildPipeline _pipeline;

    private static readonly DriverRelease Release =
        new("621.47", "GeForce Game Ready Driver", new Uri("https://us.download.nvidia.com/x/621.47.exe"), 900_000_000, null, DriverBranch.GameReady);

    public DriverBuildPipelineTests()
    {
        _pipeline = new DriverBuildPipeline(_download, _signature, _extract, _installer, _disk, _restore, _journal, _caches, _defaults,
            _nvidia, _secured.Add);
        _caches.Log = _defaults.Log = _installer.Calls;
        _installer.Drs = _defaults.Drs = _nvidia;
        _pipeline.Progress += (step, _) => { if (_steps.Count == 0 || _steps[^1] != step) _steps.Add(step); };
    }

    public void Dispose()
    {
        if (Directory.Exists(_work)) Directory.Delete(_work, true);
    }

    /// <summary>NvCPL kept (pulls in both NvContainers); the app, telemetry, ShadowPlay, PhysX and HD audio go.
    /// Phase 6 tests use "Keep my settings" (Phase 6's behaviour); clean install tests use <see cref="Clean"/>.</summary>
    private DriverPlan Plan(RestorePointChoice choice = RestorePointChoice.Default, DriverInstallType type = DriverInstallType.KeepSettings)
    {
        var all = PackageComponents.Read(FixturePackage.Create(Path.Combine(_work, "graph")), out _);
        return new DriverPlan(Release, PackageComponents.Close(all, ["Display.NvApp.NvCPL"]), Path.Combine(_work, "621.47"), choice, type);
    }

    private DriverPlan Clean() => Plan(type: DriverInstallType.Clean);

    private const string NvidiaTweak = "nvidia.0123456789.00a879cf";
    private static readonly Guid TweakBatch = Guid.NewGuid();

    /// <summary>An ApexRig NVIDIA profile change (its value 2 still on the driver) and a power plan change, both still revertible.</summary>
    private void SeedProfileChanges()
    {
        _nvidia.Values[FakeNvidia.Global][0x00a879cf] = 2;
        var at = DateTimeOffset.UtcNow.AddDays(-1);
        _journal.Append(new JournalEntry(TweakBatch, at, JournalKind.BatchStarted, null, JournalEntry.MachineTarget, null, null, null));
        _journal.Append(new JournalEntry(TweakBatch, at, JournalKind.Before, NvidiaTweak, JournalEntry.MachineTarget, 0,
            new NvidiaSnapshot("Base Profile", 0x00a879cf, 1), null));
        _journal.Append(new JournalEntry(TweakBatch, at, JournalKind.Before, "power.x", JournalEntry.MachineTarget, 0,
            new PowerSnapshot(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, 1), null));
        _journal.Append(new JournalEntry(TweakBatch, at, JournalKind.BatchCompleted, null, JournalEntry.MachineTarget, null, null, null));
    }

    private int Revertible(string tweak) => JournalQueries.RevertibleBefores(_journal.Entries, tweak).Count;
    private bool HistoryCleared => _journal.Entries.Any(e => e.Kind == JournalKind.BatchStarted && e.Detail == NvidiaHistory.ClearedDetail);

    private IEnumerable<JournalEntry> Notes => _journal.Entries.Where(e => e.Kind == JournalKind.Note);

    [Fact]
    public async Task Happy_path_runs_steps_in_order_and_journals_note()
    {
        var plan = Plan();
        var r = await _pipeline.RunAsync(plan, TestContext.Current.CancellationToken);

        r.Success.ShouldBeTrue(r.Message);
        r.RebootNeeded.ShouldBeFalse();
        r.Removed.ShouldBe(["Display.NvApp", "Display.PhysX", "HDAudio.Driver", "NvTelemetry", "ShadowPlay"], ignoreOrder: true);
        _steps.ShouldBe([DriverStep.CheckSpace, DriverStep.Download, DriverStep.Verify, DriverStep.Extract, DriverStep.Strip,
            DriverStep.Validate, DriverStep.RestorePoint, DriverStep.Reverify, DriverStep.Install, DriverStep.Done]);
        _secured.ShouldBe([plan.WorkFolder]);
        _installer.InstalledFrom.ShouldNotBeNull();
        _installer.FoldersAtInstall.ShouldNotContain("NvApp");          // slim: stripped before install
        _installer.FoldersAtInstall.ShouldContain("Display.Driver");

        var note = Notes.ShouldHaveSingleItem();
        note.Detail.ShouldNotBeNull();
        note.Detail.ShouldContain("NVIDIA driver 621.47 installed (keep settings; removed:");
        note.Detail.ShouldContain("Device Manager");
        note.TweakId.ShouldBeNull();                                      // never revertible
        _journal.Entries.ShouldContain(e => e.Kind == JournalKind.RestorePoint && e.BatchId == note.BatchId);
        _journal.Entries[^1].Kind.ShouldBe(JournalKind.BatchCompleted);
    }

    [Fact]
    public async Task Not_enough_space_fails_before_download()
    {
        _disk.Free = (long)(5.9 * GB);
        var r = await _pipeline.RunAsync(Plan(), TestContext.Current.CancellationToken);

        r.Success.ShouldBeFalse();
        r.OfferFallback.ShouldBeFalse();
        r.Message.ShouldContain("6 GB");
        _download.Calls.ShouldBe(0);
        _steps.ShouldBe([DriverStep.CheckSpace, DriverStep.Failed]);
    }

    [Fact]
    public async Task Unsigned_package_never_extracted()
    {
        _signature.Rejected.Add("621.47.exe");
        var plan = Plan();
        var r = await _pipeline.RunAsync(plan, TestContext.Current.CancellationToken);

        r.Success.ShouldBeFalse();
        r.Message.ShouldContain("signed");
        _extract.Calls.ShouldBe(0);
        _installer.InstalledFrom.ShouldBeNull();
        File.Exists(Path.Combine(plan.WorkFolder, "621.47.exe")).ShouldBeFalse();   // untrusted file not kept
    }

    [Fact]
    public async Task Swapped_setup_after_extract_never_runs()
    {
        _signature.Rejected.Add("setup.exe");
        var r = await _pipeline.RunAsync(Plan(), TestContext.Current.CancellationToken);

        r.Success.ShouldBeFalse();
        r.OfferFallback.ShouldBeFalse();
        _steps.ShouldContain(DriverStep.Reverify);
        _installer.InstalledFrom.ShouldBeNull();
        Notes.ShouldBeEmpty();
    }

    [Fact]
    public async Task Reverify_checks_nvi2_too()
    {
        _signature.Rejected.Add("NVI2.dll");
        var r = await _pipeline.RunAsync(Plan(), TestContext.Current.CancellationToken);

        r.Success.ShouldBeFalse();
        _installer.InstalledFrom.ShouldBeNull();
    }

    [Fact]
    public async Task Cancel_during_download_removes_partial_and_reports_cancelled()
    {
        _download.CancelAfterPartial = true;
        var plan = Plan();
        var r = await _pipeline.RunAsync(plan, TestContext.Current.CancellationToken);

        r.Success.ShouldBeFalse();
        r.Message.ShouldContain("Cancelled");
        r.Message.ShouldContain("current driver");
        _steps[^1].ShouldBe(DriverStep.Cancelled);
        File.Exists(Path.Combine(plan.WorkFolder, "621.47.exe")).ShouldBeFalse();
        _extract.Calls.ShouldBe(0);
        Notes.ShouldBeEmpty();
    }

    [Fact]
    public async Task Cancel_during_extract_removes_extracted_files()
    {
        _extract.CancelAfterPartial = true;
        var plan = Plan();
        var r = await _pipeline.RunAsync(plan, TestContext.Current.CancellationToken);

        _steps[^1].ShouldBe(DriverStep.Cancelled);
        r.Success.ShouldBeFalse();
        Directory.Exists(Path.Combine(plan.WorkFolder, "extracted")).ShouldBeFalse();
        _installer.InstalledFrom.ShouldBeNull();
    }

    [Fact]
    public async Task Disk_full_during_download_fails_cleanly()
    {
        _download.Throw = new IOException("There is not enough space on the disk.");
        var plan = Plan();
        var r = await _pipeline.RunAsync(plan, TestContext.Current.CancellationToken);

        r.Success.ShouldBeFalse();
        r.Message.ShouldContain("not enough space");
        _steps[^1].ShouldBe(DriverStep.Failed);
        File.Exists(Path.Combine(plan.WorkFolder, "621.47.exe")).ShouldBeFalse();
    }

    [Fact]
    public async Task Restore_point_failure_stops_unless_overridden()
    {
        _restore.DefaultOutcome = RestorePointOutcome.Disabled;
        var r = await _pipeline.RunAsync(Plan(), TestContext.Current.CancellationToken);

        r.Success.ShouldBeFalse();
        r.RestorePointBlocked.ShouldNotBeNull().Outcome.ShouldBe(RestorePointOutcome.Disabled);
        _installer.InstalledFrom.ShouldBeNull();
        Notes.ShouldBeEmpty();

        // The user picks "I have my own backup"; the run reuses the downloaded package and installs.
        var calls = _download.Calls;
        var again = await _pipeline.RunAsync(Plan(RestorePointChoice.OwnBackup), TestContext.Current.CancellationToken);
        again.Success.ShouldBeTrue(again.Message);
        again.RestorePointBlocked.ShouldBeNull();
        _download.Calls.ShouldBe(calls);
        _journal.Entries.ShouldContain(e => e.Kind == JournalKind.OwnBackupAcknowledged);
        Notes.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Installer_failure_offers_fallback_and_journals_nothing()
    {
        _installer.ExitCode = -522190823;
        var r = await _pipeline.RunAsync(Plan(), TestContext.Current.CancellationToken);

        r.Success.ShouldBeFalse();
        r.OfferFallback.ShouldBeTrue();
        r.Message.ShouldContain(_installer.LogFolder);
        _steps[^1].ShouldBe(DriverStep.Failed);
        Notes.ShouldBeEmpty();
        _journal.Entries.ShouldNotContain(e => e.Kind == JournalKind.Applied || e.Kind == JournalKind.Before);
    }

    [Fact]
    public async Task Exit_code_1_is_success_with_reboot()
    {
        _installer.ExitCode = 1;
        var r = await _pipeline.RunAsync(Plan(), TestContext.Current.CancellationToken);

        r.Success.ShouldBeTrue();
        r.RebootNeeded.ShouldBeTrue();
        r.Message.ShouldContain("Restart");
        Notes.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Fallback_installs_full_then_uninstalls_unkept_in_reverse_dependency_order()
    {
        var plan = Plan();
        _installer.ExitCode = 5;
        (await _pipeline.RunAsync(plan, TestContext.Current.CancellationToken)).OfferFallback.ShouldBeTrue();

        _installer.ExitCode = 0;
        _installer.InstallAll = true;
        _steps.Clear();
        var r = await _pipeline.RunFallbackAsync(plan, TestContext.Current.CancellationToken);

        r.Success.ShouldBeTrue(r.Message);
        _installer.FoldersAtInstall.ShouldContain("NvApp");             // full package: nothing stripped
        _steps.ShouldNotContain(DriverStep.Strip);
        _steps.ShouldContain(DriverStep.Uninstall);
        var order = _installer.Uninstalled;
        order.ShouldBe(["Display.NvApp", "Display.PhysX", "HDAudio.Driver", "NvTelemetry", "ShadowPlay"], ignoreOrder: true);
        order.IndexOf("Display.NvApp").ShouldBeLessThan(order.IndexOf("NvTelemetry"));
        order.IndexOf("Display.NvApp").ShouldBeLessThan(order.IndexOf("ShadowPlay"));
        order.ShouldNotContain("Display.Driver");
        order.ShouldNotContain("NvContainer.LocalSystem");
        r.Removed.ShouldBe(order, ignoreOrder: true);
        Notes.ShouldHaveSingleItem().Detail!.ShouldContain("(keep settings, full fallback; removed:");
    }

    [Fact]
    public async Task Fallback_reports_extras_it_could_not_remove()
    {
        _installer.InstallAll = true;
        _installer.FailUninstall.Add("ShadowPlay");
        var r = await _pipeline.RunFallbackAsync(Plan(), TestContext.Current.CancellationToken);

        r.Success.ShouldBeTrue();                                         // the driver itself is installed
        r.Removed.ShouldNotContain("ShadowPlay");
        r.Message.ShouldContain("ShadowPlay");
    }

    [Fact]
    public async Task Validation_problem_stops_before_install()
    {
        // A kept component lists a file that lives in a folder the strip removes: NVIDIA would call this tampering.
        _extract.AfterExtract = root =>
        {
            var nvi = Path.Combine(root, "NvCpl", "NvCPL.nvi");
            File.WriteAllText(nvi, File.ReadAllText(nvi).Replace("<file name=\"nvcplui.exe\"/>",
                "<file name=\"nvcplui.exe\"/><file name=\"..\\ShadowPlay\\nvsphelper64.exe\"/>"));
        };
        var r = await _pipeline.RunAsync(Plan(), TestContext.Current.CancellationToken);

        r.Success.ShouldBeFalse();
        r.Message.ShouldContain("nvsphelper64.exe");
        _steps[^1].ShouldBe(DriverStep.Failed);
        _steps.ShouldNotContain(DriverStep.RestorePoint);
        _installer.InstalledFrom.ShouldBeNull();
        Notes.ShouldBeEmpty();
    }

    [Fact]
    public async Task Files_already_missing_from_nvidias_package_are_not_problems()
    {
        // e.g. ARM64-only files listed in the manifest but absent from the x64 package.
        _extract.AfterExtract = root => File.Delete(Path.Combine(root, "NvCpl", "nvcplui.exe"));
        var r = await _pipeline.RunAsync(Plan(), TestContext.Current.CancellationToken);
        r.Success.ShouldBeTrue(r.Message);
    }

    // ---- clean install (Phase 7, spec 5.1) ----

    [Fact]
    public async Task Clean_passes_clean_flag()
    {
        SeedProfileChanges();
        var r = await _pipeline.RunAsync(Clean(), TestContext.Current.CancellationToken);

        r.Success.ShouldBeTrue(r.Message);
        _installer.CleanFlags.ShouldBe([true]);
        _defaults.Calls.ShouldBe(0);                                      // -clean accepted: NVIDIA reset the settings itself
        _steps.ShouldBe([DriverStep.CheckSpace, DriverStep.Download, DriverStep.Verify, DriverStep.Extract, DriverStep.Strip,
            DriverStep.Validate, DriverStep.RestorePoint, DriverStep.RemoveOld, DriverStep.Reverify, DriverStep.Install,
            DriverStep.ClearCaches, DriverStep.Done]);
        var note = Notes.ShouldHaveSingleItem().Detail.ShouldNotBeNull();
        note.ShouldContain("NVIDIA driver 621.47 installed (clean; removed:");
        note.ShouldContain("; NVIDIA settings reset to defaults)");
        note.ShouldContain("Device Manager");
    }

    [Fact]
    public async Task Keep_settings_does_not_pass_clean_flag()
    {
        SeedProfileChanges();
        _installer.Installed.Add("Display.NvApp");
        var r = await _pipeline.RunAsync(Plan(), TestContext.Current.CancellationToken);

        r.Success.ShouldBeTrue(r.Message);
        _installer.CleanFlags.ShouldBe([false]);
        _installer.Uninstalled.ShouldBeEmpty();                           // no RemoveOld
        _steps.ShouldNotContain(DriverStep.RemoveOld);
        _steps.ShouldNotContain(DriverStep.ClearCaches);
        _caches.Calls.ShouldBeEmpty();
        _defaults.Calls.ShouldBe(0);
        HistoryCleared.ShouldBeFalse();
        Revertible(NvidiaTweak).ShouldBe(1);
        Notes.ShouldHaveSingleItem().Detail!.ShouldContain("installed (keep settings; removed:");
    }

    [Fact]
    public async Task Remove_old_skips_kept_and_display_driver()
    {
        // Kept: NvCPL and both NvContainers. Old extras: the NVIDIA app, telemetry and a component the new package lacks.
        _installer.Installed.AddRange(["Display.NvApp.NvCPL", "NvContainer.Session", "NvContainer.LocalSystem",
            "NvTelemetry", "Display.NvApp", "FrameViewSdk"]);
        var r = await _pipeline.RunAsync(Clean(), TestContext.Current.CancellationToken);

        r.Success.ShouldBeTrue(r.Message);
        var order = _installer.Uninstalled;
        order.ShouldBe(["Display.NvApp", "FrameViewSdk", "NvTelemetry"], ignoreOrder: true);
        order.IndexOf("Display.NvApp").ShouldBeLessThan(order.IndexOf("NvTelemetry"));   // dependents first
        _installer.Calls.IndexOf("install").ShouldBeGreaterThan(_installer.Calls.LastIndexOf("uninstall NvTelemetry"));
        r.Removed.ShouldContain("FrameViewSdk");
        r.NotRemoved.ShouldBeEmpty();
        Notes.ShouldHaveSingleItem().Detail!.ShouldContain("FrameViewSdk");
    }

    [Fact]
    public void Packages_to_remove_excludes_kept_and_display_driver()
    {
        var keep = new HashSet<string>(["Display.Driver", "Display.NvApp.NvCPL"], StringComparer.Ordinal);
        DriverBuildPipeline.PackagesToRemove(["Display.Driver", "Display.NvApp.NvCPL", "ShadowPlay", "Display.NvApp"], keep)
            .ShouldBe(["Display.NvApp", "ShadowPlay"]);
        DriverBuildPipeline.PackagesToRemove(["Display.Driver"], new HashSet<string>(StringComparer.Ordinal)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Remove_old_failure_is_reported_not_fatal()
    {
        _installer.Installed.AddRange(["Display.NvApp", "FrameViewSdk"]);
        _installer.FailUninstall.Add("FrameViewSdk");
        var r = await _pipeline.RunAsync(Clean(), TestContext.Current.CancellationToken);

        r.Success.ShouldBeTrue(r.Message);
        _installer.CleanFlags.ShouldBe([true]);                           // the install still ran
        r.NotRemoved.ShouldBe(["FrameViewSdk"]);
        r.Removed.ShouldNotContain("FrameViewSdk");
        r.Message.ShouldContain("FrameViewSdk");
    }

    [Fact]
    public async Task Clean_clears_caches_and_history_after_success()
    {
        SeedProfileChanges();
        _caches.Result = new CacheClearResult(12, [@"C:\Users\u\AppData\Local\NVIDIA\DXCache\locked.bin"], false);
        var r = await _pipeline.RunAsync(Clean(), TestContext.Current.CancellationToken);

        r.Success.ShouldBeTrue(r.Message);
        _caches.Calls.ShouldBe([false]);                                  // signed-in user only
        _installer.Calls.IndexOf("install").ShouldBeLessThan(_installer.Calls.IndexOf("caches"));
        HistoryCleared.ShouldBeTrue();
        Revertible(NvidiaTweak).ShouldBe(0);
        Revertible("power.x").ShouldBe(1);
        r.Message.ShouldContain("couldn't be removed and was left in place");   // the locked cache file
    }

    [Fact]
    public async Task Failed_install_clears_nothing()
    {
        SeedProfileChanges();
        _installer.ExitCode = 5;
        var r = await _pipeline.RunAsync(Clean(), TestContext.Current.CancellationToken);

        r.Success.ShouldBeFalse();
        _caches.Calls.ShouldBeEmpty();
        _defaults.Calls.ShouldBe(0);
        HistoryCleared.ShouldBeFalse();
        Revertible(NvidiaTweak).ShouldBe(1);
        Notes.ShouldBeEmpty();
        _steps.ShouldNotContain(DriverStep.ClearCaches);
    }

    [Fact]
    public async Task Clean_failure_retries_without_clean_then_drs_reset()
    {
        SeedProfileChanges();
        _installer.ExitCodes.Enqueue(-522190823);                         // -clean refused
        _installer.ExitCodes.Enqueue(1);                                  // plain install fine (reboot needed)
        var r = await _pipeline.RunAsync(Clean(), TestContext.Current.CancellationToken);

        r.Success.ShouldBeTrue(r.Message);
        r.RebootNeeded.ShouldBeTrue();
        _installer.CleanFlags.ShouldBe([true, false]);
        _defaults.Calls.ShouldBe(1);
        _installer.Calls.IndexOf("defaults").ShouldBeGreaterThan(_installer.Calls.LastIndexOf("install"));
        _caches.Calls.ShouldBe([false]);
        HistoryCleared.ShouldBeTrue();
        Revertible(NvidiaTweak).ShouldBe(0);
        Notes.ShouldHaveSingleItem().Detail!.ShouldContain("settings reset through NVIDIA's driver API");
    }

    [Fact]
    public async Task Drs_reset_failure_keeps_history()
    {
        SeedProfileChanges();
        _installer.ExitCodes.Enqueue(5);
        _installer.ExitCodes.Enqueue(0);
        _defaults.Result = false;
        var r = await _pipeline.RunAsync(Clean(), TestContext.Current.CancellationToken);

        r.Success.ShouldBeTrue(r.Message);
        HistoryCleared.ShouldBeFalse();                                   // the old values are still on the driver
        Revertible(NvidiaTweak).ShouldBe(1);
        r.Message.ShouldContain("couldn't be reset");
        Notes.ShouldHaveSingleItem().Detail!.ShouldNotContain("reset to defaults");
    }

    [Fact]
    public async Task Drs_reset_exception_never_fails_the_install()
    {
        SeedProfileChanges();
        _defaults.Throw = new DllNotFoundException("nvapi64.dll");
        _installer.ExitCodes.Enqueue(5);
        _installer.ExitCodes.Enqueue(0);
        var r = await _pipeline.RunAsync(Clean(), TestContext.Current.CancellationToken);

        r.Success.ShouldBeTrue(r.Message);
        HistoryCleared.ShouldBeFalse();
        r.Message.ShouldContain("couldn't be reset");
    }

    [Fact]
    public async Task Both_attempts_fail_offers_fallback()
    {
        _installer.ExitCodes.Enqueue(5);
        _installer.ExitCodes.Enqueue(7);
        var r = await _pipeline.RunAsync(Clean(), TestContext.Current.CancellationToken);

        r.Success.ShouldBeFalse();
        r.OfferFallback.ShouldBeTrue();
        r.Message.ShouldContain("code 7");
        _installer.CleanFlags.ShouldBe([true, false]);
        _defaults.Calls.ShouldBe(0);
        _caches.Calls.ShouldBeEmpty();
        Notes.ShouldBeEmpty();
    }

    [Fact]
    public async Task Fallback_keeps_install_type()
    {
        _installer.InstallAll = true;
        var clean = await _pipeline.RunFallbackAsync(Clean(), TestContext.Current.CancellationToken);
        clean.Success.ShouldBeTrue(clean.Message);
        _installer.CleanFlags.ShouldBe([true]);
        _caches.Calls.ShouldBe([false]);
        Notes.Last().Detail!.ShouldContain("(clean, full fallback; removed:");

        _installer.CleanFlags.Clear();
        _caches.Calls.Clear();
        var keep = await _pipeline.RunFallbackAsync(Plan(), TestContext.Current.CancellationToken);
        keep.Success.ShouldBeTrue(keep.Message);
        _installer.CleanFlags.ShouldBe([false]);
        _caches.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task No_interactive_user_skips_user_caches()
    {
        _caches.Result = new CacheClearResult(4, [], UserCachesSkipped: true);
        var r = await _pipeline.RunAsync(Clean(), TestContext.Current.CancellationToken);

        r.Success.ShouldBeTrue(r.Message);
        _caches.Calls.ShouldBe([false]);
        r.Message.ShouldContain("no signed-in user");
    }

    // ---- clean install: is the settings reset real? (spec 5.1: the wording stays true either way) ----

    [Fact]
    public async Task Clean_reset_verified_by_reading_apexrigs_values_back()
    {
        SeedProfileChanges();
        var r = await _pipeline.RunAsync(Clean(), TestContext.Current.CancellationToken);

        r.Success.ShouldBeTrue(r.Message);
        _defaults.Calls.ShouldBe(0);                                      // -clean really reset them
        HistoryCleared.ShouldBeTrue();
        Revertible(NvidiaTweak).ShouldBe(0);
        r.Message.ShouldContain("NVIDIA settings are back at their defaults");
        Notes.ShouldHaveSingleItem().Detail!.ShouldContain("; NVIDIA settings reset to defaults)");
    }

    [Fact]
    public async Task Clean_flag_silently_ignored_resets_through_the_driver_api()
    {
        SeedProfileChanges();
        _installer.CleanResets = false;                                   // exit 0, but ApexRig's value is still set
        var r = await _pipeline.RunAsync(Clean(), TestContext.Current.CancellationToken);

        r.Success.ShouldBeTrue(r.Message);
        _installer.CleanFlags.ShouldBe([true]);                           // no second install
        _defaults.Calls.ShouldBe(1);
        _installer.Calls.IndexOf("defaults").ShouldBeGreaterThan(_installer.Calls.IndexOf("install"));
        HistoryCleared.ShouldBeTrue();
        Revertible(NvidiaTweak).ShouldBe(0);
        r.Message.ShouldContain("NVIDIA settings are back at their defaults");
        Notes.ShouldHaveSingleItem().Detail!.ShouldContain("settings reset through NVIDIA's driver API");
    }

    [Fact]
    public async Task Clean_flag_ignored_and_driver_api_fails_keeps_history_and_says_so()
    {
        SeedProfileChanges();
        _installer.CleanResets = false;
        _defaults.Result = false;
        var r = await _pipeline.RunAsync(Clean(), TestContext.Current.CancellationToken);

        r.Success.ShouldBeTrue(r.Message);
        _defaults.Calls.ShouldBe(1);
        HistoryCleared.ShouldBeFalse();
        Revertible(NvidiaTweak).ShouldBe(1);
        r.Message.ShouldContain("couldn't be confirmed reset");
        r.Message.ShouldNotContain("back at their defaults");
        var note = Notes.ShouldHaveSingleItem().Detail!;
        note.ShouldContain("couldn't be confirmed reset");
        note.ShouldNotContain("reset to defaults");
    }

    [Fact]
    public async Task Value_unreadable_after_install_counts_as_not_reset()
    {
        SeedProfileChanges();
        _installer.AfterInstall = () => _nvidia.ReadFails = true;         // the new driver won't answer
        _defaults.Result = false;
        var r = await _pipeline.RunAsync(Clean(), TestContext.Current.CancellationToken);

        r.Success.ShouldBeTrue(r.Message);
        HistoryCleared.ShouldBeFalse();
        r.Message.ShouldContain("couldn't be confirmed reset");
    }

    [Fact]
    public async Task Nothing_to_verify_uses_clean_flag_but_claims_no_verified_reset()
    {
        // An ApexRig change that set the profile back to the driver default: nothing on the driver to check afterwards.
        var at = DateTimeOffset.UtcNow.AddDays(-1);
        _journal.Append(new JournalEntry(TweakBatch, at, JournalKind.BatchStarted, null, JournalEntry.MachineTarget, null, null, null));
        _journal.Append(new JournalEntry(TweakBatch, at, JournalKind.Before, NvidiaTweak, JournalEntry.MachineTarget, 0,
            new NvidiaSnapshot(FakeNvidia.Global, 0x00a879cf, 1), null));
        _journal.Append(new JournalEntry(TweakBatch, at, JournalKind.BatchCompleted, null, JournalEntry.MachineTarget, null, null, null));
        var r = await _pipeline.RunAsync(Clean(), TestContext.Current.CancellationToken);

        r.Success.ShouldBeTrue(r.Message);
        _installer.CleanFlags.ShouldBe([true]);
        _defaults.Calls.ShouldBe(0);
        HistoryCleared.ShouldBeFalse();                                   // clears nothing it couldn't check
        Revertible(NvidiaTweak).ShouldBe(1);
        r.Message.ShouldContain("NVIDIA's clean-install option was used");
        r.Message.ShouldNotContain("back at their defaults");
        var note = Notes.ShouldHaveSingleItem().Detail!;
        note.ShouldContain("clean-install option used");
        note.ShouldNotContain("reset to defaults");
    }

    [Fact]
    public async Task Nothing_in_history_at_all_uses_clean_flag_and_says_so()
    {
        var r = await _pipeline.RunAsync(Clean(), TestContext.Current.CancellationToken);

        r.Success.ShouldBeTrue(r.Message);
        _defaults.Calls.ShouldBe(0);
        HistoryCleared.ShouldBeFalse();
        r.Message.ShouldContain("NVIDIA's clean-install option was used");
        r.Message.ShouldNotContain("History still");                      // nothing there to talk about
    }

    // ---- after the install: a follow-up step failing never turns it into "your driver hasn't been changed" ----

    [Fact]
    public async Task History_update_failure_after_install_still_reports_the_install()
    {
        SeedProfileChanges();
        var journal = new FailingJournal(_journal) { FailOn = e => e.Detail == NvidiaHistory.ClearedDetail };
        var p = new DriverBuildPipeline(_download, _signature, _extract, _installer, _disk, _restore, journal, _caches, _defaults,
            _nvidia, _secured.Add);
        var r = await p.RunAsync(Clean(), TestContext.Current.CancellationToken);

        r.Success.ShouldBeTrue(r.Message);
        r.Message.ShouldContain("NVIDIA driver 621.47 is installed");
        r.Message.ShouldContain("History couldn't be updated");
        r.Message.ShouldNotContain("hasn't been changed");
        Notes.ShouldHaveSingleItem().Detail!.ShouldContain("installed (clean;");
        _journal.Entries[^1].Kind.ShouldBe(JournalKind.BatchCompleted);
        _caches.Calls.ShouldBe([false]);
    }

    [Fact]
    public async Task Note_write_failure_after_install_still_reports_the_install()
    {
        var journal = new FailingJournal(_journal) { FailOn = e => e.Kind == JournalKind.Note };
        var p = new DriverBuildPipeline(_download, _signature, _extract, _installer, _disk, _restore, journal, _caches, _defaults,
            _nvidia, _secured.Add);
        var r = await p.RunAsync(Clean(), TestContext.Current.CancellationToken);

        r.Success.ShouldBeTrue(r.Message);
        r.Message.ShouldContain("NVIDIA driver 621.47 is installed, but History couldn't record it");
        r.Message.ShouldNotContain("hasn't been changed");
        _installer.CleanFlags.ShouldBe([true]);
    }

    [Fact]
    public async Task Cache_clear_failure_after_install_still_reports_the_install()
    {
        SeedProfileChanges();
        _caches.Throw = new InvalidCastException("unexpected");
        var r = await _pipeline.RunAsync(Clean(), TestContext.Current.CancellationToken);

        r.Success.ShouldBeTrue(r.Message);
        r.Message.ShouldContain("shader caches couldn't be cleared");
        r.Message.ShouldNotContain("hasn't been changed");
        HistoryCleared.ShouldBeTrue();
        Notes.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Fallback_listing_failure_after_install_still_reports_the_install()
    {
        _installer.InstallAll = true;
        _installer.ListThrowsAfterInstall = true;
        var r = await _pipeline.RunFallbackAsync(Plan(), TestContext.Current.CancellationToken);

        r.Success.ShouldBeTrue(r.Message);
        r.Message.ShouldContain("is installed");
        r.Message.ShouldContain("couldn't be removed");
        r.Message.ShouldNotContain("hasn't been changed");
        Notes.ShouldHaveSingleItem();
    }

    // ---- deep clean ----

    private DriverBuildPipeline DeepPipeline(FakeDeepClean deep, bool portable = true)
    {
        var p = new DriverBuildPipeline(_download, _signature, _extract, _installer, _disk, _restore, _journal, _caches, _defaults,
            _nvidia, _secured.Add, deepClean: new DeepCleanLaunch(deep, @"C:\Apps\ApexRig-Control.exe", portable));
        p.Progress += (step, _) => { if (_steps.Count == 0 || _steps[^1] != step) _steps.Add(step); };
        return p;
    }

    [Fact]
    public async Task Deep_clean_stops_after_restore_point_and_hands_over()
    {
        _installer.Installed.Add("Display.NvApp");
        var deep = new FakeDeepClean();
        var plan = Clean() with { DeepClean = true, SuspendBitLocker = true };
        var r = await DeepPipeline(deep).RunAsync(plan, TestContext.Current.CancellationToken);

        r.Success.ShouldBeTrue(r.Message);
        r.RebootNeeded.ShouldBeTrue();
        deep.Launched.ShouldHaveSingleItem().ShouldBe((plan, DriverBuildPipeline.ExtractedPath(plan), true, @"C:\Apps\ApexRig-Control.exe", true));
        _steps.ShouldBe([DriverStep.CheckSpace, DriverStep.Download, DriverStep.Verify, DriverStep.Extract, DriverStep.Strip,
            DriverStep.Validate, DriverStep.RestorePoint, DriverStep.DeepClean, DriverStep.Done]);
        _installer.Calls.ShouldBeEmpty();   // nothing removed or installed in this Windows session
        _caches.Calls.ShouldBeEmpty();
        _restore.Calls.ShouldHaveSingleItem();
        _journal.Entries.Single(e => e.Kind == JournalKind.BatchCompleted).Detail.ShouldNotBeNull().ShouldContain("deep clean");
    }

    [Fact]
    public async Task Deep_clean_refused_before_anything_is_downloaded()
    {
        var deep = new FakeDeepClean { Refusal = PreflightRefusal.OnBattery };
        var r = await DeepPipeline(deep).RunAsync(Clean() with { DeepClean = true }, TestContext.Current.CancellationToken);

        r.Success.ShouldBeFalse();
        r.Message.ShouldContain("battery");
        _download.Calls.ShouldBe(0);
        deep.Launched.ShouldBeEmpty();
    }

    [Fact]
    public async Task Deep_clean_checked_again_at_hand_over()
    {
        // Plugged in when it started; on battery by the time the (long) download and restore point are done.
        var deep = new FakeDeepClean();
        deep.Refusals.Enqueue(PreflightRefusal.None);
        deep.Refusals.Enqueue(PreflightRefusal.OnBattery);
        var r = await DeepPipeline(deep).RunAsync(Clean() with { DeepClean = true }, TestContext.Current.CancellationToken);

        r.Success.ShouldBeFalse();
        r.Message.ShouldContain("battery");
        deep.Checks.ShouldBe(2);
        deep.Launched.ShouldBeEmpty();
        _installer.Calls.ShouldBeEmpty();
        _journal.Entries.Single(e => e.Kind == JournalKind.BatchCompleted).Detail.ShouldNotBeNull().ShouldContain("battery");
    }

    [Fact]
    public async Task Deep_clean_launch_throwing_anything_is_reported()
    {
        var deep = new FakeDeepClean { Throw = new ArgumentException("Not a drive letter: ?:") };
        var r = await DeepPipeline(deep).RunAsync(Clean() with { DeepClean = true }, TestContext.Current.CancellationToken);
        r.Success.ShouldBeFalse();
        r.Message.ShouldContain("Not a drive letter");
    }

    [Fact]
    public async Task Deep_clean_bitlocker_declined_installs_nothing()
    {
        var deep = new FakeDeepClean { Decline = true };
        var r = await DeepPipeline(deep).RunAsync(Clean() with { DeepClean = true }, TestContext.Current.CancellationToken);

        r.Success.ShouldBeFalse();
        r.Message.ShouldContain("BitLocker");
        _installer.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task Deep_clean_launch_failure_is_reported_and_installs_nothing()
    {
        var deep = new FakeDeepClean { Throw = new InvalidOperationException("Couldn't create the deep-clean service") };
        var r = await DeepPipeline(deep).RunAsync(Clean() with { DeepClean = true }, TestContext.Current.CancellationToken);

        r.Success.ShouldBeFalse();
        r.Message.ShouldContain("deep-clean service");
        _installer.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task Deep_clean_needs_clean_install_and_a_launcher()
    {
        var keep = await DeepPipeline(new FakeDeepClean()).RunAsync(Plan() with { DeepClean = true }, TestContext.Current.CancellationToken);
        keep.Success.ShouldBeFalse();
        var none = await _pipeline.RunAsync(Clean() with { DeepClean = true }, TestContext.Current.CancellationToken);
        none.Success.ShouldBeFalse();
        var fallback = await DeepPipeline(new FakeDeepClean()).RunFallbackAsync(Clean() with { DeepClean = true }, TestContext.Current.CancellationToken);
        fallback.Success.ShouldBeFalse();
        _download.Calls.ShouldBe(0);
        _installer.Calls.ShouldBeEmpty();
    }

    // ---- fakes ----

    private sealed class FakeDeepClean : IDeepCleanPreflight
    {
        public PreflightRefusal Refusal;
        /// <summary>Answers for successive checks; <see cref="Refusal"/> once empty.</summary>
        public Queue<PreflightRefusal> Refusals { get; } = new();
        public int Checks;
        public bool Decline;
        public Exception? Throw;
        public List<(DriverPlan Plan, string Extracted, bool BitLockerAnswer, string AppExe, bool Portable)> Launched { get; } = [];

        public PreflightRefusal Check()
        {
            Checks++;
            return Refusals.Count > 0 ? Refusals.Dequeue() : Refusal;
        }

        public DeepCleanState? Launch(DeepCleanRequest request, Func<bool> askBitLocker, string appExe, bool portable) =>
            throw new NotSupportedException("the NVIDIA pipeline launches through its DriverPlan overload");

        public DeepCleanState? Launch(DriverPlan plan, string extracted, Func<bool> askBitLocker, string appExe, bool portable)
        {
            Launched.Add((plan, extracted, askBitLocker(), appExe, portable));
            if (Throw is not null) throw Throw;
            if (Decline) return null;
            return new DeepCleanState(1, Guid.NewGuid(), plan.Release.Version, plan.Keep.Order(StringComparer.Ordinal).ToList(),
                plan.WorkFolder, extracted, appExe, DeepCleanStage.Staged, false, null, [], DateTimeOffset.UtcNow);
        }
    }

    private sealed class FakeDownloader : IDriverDownloader
    {
        public int Calls;
        public bool CancelAfterPartial;
        public Exception? Throw;

        public Task DownloadAsync(Uri url, string file, IProgress<double> progress, CancellationToken ct)
        {
            Calls++;
            File.WriteAllText(file, "partial");
            progress.Report(0.5);
            if (CancelAfterPartial) throw new OperationCanceledException();   // real downloader also deletes; pipeline must not rely on it
            if (Throw is not null) throw Throw;
            File.WriteAllText(file, "package");
            progress.Report(1);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeSignature : INvidiaSignature
    {
        public HashSet<string> Rejected { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool IsSignedByNvidia(string file) => File.Exists(file) || Path.GetFileName(file) == "NVI2.dll"
            ? !Rejected.Contains(Path.GetFileName(file))
            : false;
    }

    private sealed class FakeExtractor : IPackageExtractor
    {
        public int Calls;
        public bool CancelAfterPartial;
        public Action<string>? AfterExtract;

        public Task ExtractAsync(string package, string destination, CancellationToken ct)
        {
            Calls++;
            FixturePackage.Create(destination);
            if (CancelAfterPartial) throw new OperationCanceledException();
            AfterExtract?.Invoke(destination);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeInstaller : IDriverInstaller
    {
        public int ExitCode;
        /// <summary>Exit codes for successive installs; <see cref="ExitCode"/> once empty.</summary>
        public Queue<int> ExitCodes { get; } = new();
        public List<bool> CleanFlags { get; } = [];
        /// <summary>Order of what touched the PC ("uninstall X", "install", plus "caches"/"defaults" from the other fakes).</summary>
        public List<string> Calls { get; } = [];
        public bool InstallAll;
        public string? InstalledFrom;
        public List<string> FoldersAtInstall { get; } = [];
        public List<string> Installed { get; } = ["Display.Driver"];
        public List<string> Uninstalled { get; } = [];
        public HashSet<string> FailUninstall { get; } = [];
        public string LogFolder => @"C:\ProgramData\NVIDIA";
        /// <summary>The driver whose user-set values an accepted <c>-clean</c> removes.</summary>
        public FakeNvidia? Drs;
        /// <summary>false: <c>-clean</c> exits 0 but leaves the settings alone (silently ignored).</summary>
        public bool CleanResets = true;
        public Action? AfterInstall;
        public bool ListThrowsAfterInstall;

        public Task<int> InstallAsync(string root, bool clean, CancellationToken ct)
        {
            CleanFlags.Add(clean);
            Calls.Add("install");
            var code = ExitCodes.Count > 0 ? ExitCodes.Dequeue() : ExitCode;
            if (clean && CleanResets && code is 0 or 1 && Drs is not null)
                foreach (var profile in Drs.Values.Values) profile.Clear();
            AfterInstall?.Invoke();
            InstalledFrom = root;
            FoldersAtInstall.Clear();
            FoldersAtInstall.AddRange(Directory.GetDirectories(root).Select(Path.GetFileName)!);
            if (InstallAll && code is 0 or 1)
                Installed.AddRange(PackageComponents.Read(root, out _).Select(c => c.Name).Where(n => !Installed.Contains(n)));
            return Task.FromResult(code);
        }

        public IReadOnlyList<string> InstalledPackages() => ListThrowsAfterInstall && CleanFlags.Count > 0
            ? throw new IOException("the uninstall list couldn't be read")
            : Installed.ToList();

        public Task<bool> UninstallAsync(string package, CancellationToken ct)
        {
            Calls.Add("uninstall " + package);
            if (FailUninstall.Contains(package) || !Installed.Remove(package)) return Task.FromResult(false);
            Uninstalled.Add(package);
            return Task.FromResult(true);
        }
    }

    private sealed class FakeCaches : IShaderCaches
    {
        public List<bool> Calls { get; } = [];
        public List<string>? Log;
        public CacheClearResult Result = new(3, [], false);
        public Exception? Throw;

        public CacheClearResult Clear(bool allUsers)
        {
            Calls.Add(allUsers);
            Log?.Add("caches");
            if (Throw is not null) throw Throw;
            return Result;
        }
    }

    private sealed class FakeDefaults : INvidiaDefaults
    {
        public int Calls;
        public List<string>? Log;
        public bool Result = true;
        public Exception? Throw;
        /// <summary>Its user-set values go when the reset succeeds.</summary>
        public FakeNvidia? Drs;

        public bool RestoreAllDefaults()
        {
            Calls++;
            if (Throw is not null) throw Throw;
            Log?.Add("defaults");
            if (Result && Drs is not null)
                foreach (var profile in Drs.Values.Values) profile.Clear();
            return Result;
        }
    }

    /// <summary>The pipeline's journal, failing the appends <see cref="FailOn"/> picks.</summary>
    private sealed class FailingJournal(MemoryJournal inner) : IJournal
    {
        public Func<JournalEntry, bool> FailOn = _ => false;

        public void Append(JournalEntry e)
        {
            if (FailOn(e)) throw new IOException("journal.jsonl is in use by another process");
            inner.Append(e);
        }

        public JournalReadResult ReadAll() => inner.ReadAll();
    }

    private sealed class FakeDisk : IDiskSpace
    {
        public long Free;
        public long FreeBytes(string path) => Free;
        public IReadOnlyList<string> FixedDrives() => [@"C:\"];
    }
}
