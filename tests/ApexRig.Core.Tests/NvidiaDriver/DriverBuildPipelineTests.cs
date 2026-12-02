using ApexRig.Core.Journal;
using ApexRig.Core.NvidiaDriver;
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
    private readonly List<string> _secured = [];
    private readonly List<DriverStep> _steps = [];
    private readonly DriverBuildPipeline _pipeline;

    private static readonly DriverRelease Release =
        new("621.47", "GeForce Game Ready Driver", new Uri("https://us.download.nvidia.com/x/621.47.exe"), 900_000_000, null, DriverBranch.GameReady);

    public DriverBuildPipelineTests()
    {
        _pipeline = new DriverBuildPipeline(_download, _signature, _extract, _installer, _disk, _restore, _journal, _secured.Add);
        _pipeline.Progress += (step, _) => { if (_steps.Count == 0 || _steps[^1] != step) _steps.Add(step); };
    }

    public void Dispose()
    {
        if (Directory.Exists(_work)) Directory.Delete(_work, true);
    }

    /// <summary>NvCPL kept (pulls in both NvContainers); the app, telemetry, ShadowPlay, PhysX and HD audio go.</summary>
    private DriverPlan Plan(RestorePointChoice choice = RestorePointChoice.Default)
    {
        var all = PackageComponents.Read(FixturePackage.Create(Path.Combine(_work, "graph")), out _);
        return new DriverPlan(Release, PackageComponents.Close(all, ["Display.NvApp.NvCPL"]), Path.Combine(_work, "621.47"), choice);
    }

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
        note.Detail.ShouldContain("NVIDIA driver 621.47 installed (slim; removed:");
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
        Notes.ShouldHaveSingleItem().Detail!.ShouldContain("(full fallback; removed:");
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

    // ---- fakes ----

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
        public bool InstallAll;
        public string? InstalledFrom;
        public List<string> FoldersAtInstall { get; } = [];
        public List<string> Installed { get; } = ["Display.Driver"];
        public List<string> Uninstalled { get; } = [];
        public HashSet<string> FailUninstall { get; } = [];
        public string LogFolder => @"C:\ProgramData\NVIDIA";

        public Task<int> InstallAsync(string root, CancellationToken ct)
        {
            InstalledFrom = root;
            FoldersAtInstall.Clear();
            FoldersAtInstall.AddRange(Directory.GetDirectories(root).Select(Path.GetFileName)!);
            if (InstallAll && ExitCode is 0 or 1)
                Installed.AddRange(PackageComponents.Read(root, out _).Select(c => c.Name).Where(n => !Installed.Contains(n)));
            return Task.FromResult(ExitCode);
        }

        public IReadOnlyList<string> InstalledPackages() => Installed.ToList();

        public Task<bool> UninstallAsync(string package, CancellationToken ct)
        {
            if (FailUninstall.Contains(package) || !Installed.Remove(package)) return Task.FromResult(false);
            Uninstalled.Add(package);
            return Task.FromResult(true);
        }
    }

    private sealed class FakeDisk : IDiskSpace
    {
        public long Free;
        public long FreeBytes(string path) => Free;
        public IReadOnlyList<string> FixedDrives() => [@"C:\"];
    }
}
