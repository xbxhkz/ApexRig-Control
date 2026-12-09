using ApexRig.Core.AmdDriver;
using ApexRig.Core.IntelDriver;
using ApexRig.Core.Journal;
using ApexRig.Core.Platform;
using ApexRig.Core.Tests.Fakes;

namespace ApexRig.Core.Tests.IntelDriver;

public sealed class IntelGpuAndPageTests
{
    [Theory]
    [InlineData(@"PCI\VEN_8086&DEV_7D67&SUBSYS_14741462&REV_06\3&11583659&0&10", @"PCI\VEN_8086&DEV_7D67")]
    [InlineData(@"pci\ven_8086&dev_e20b&subsys_0", @"PCI\VEN_8086&DEV_E20B")]
    [InlineData(@"PCI\VEN_10DE&DEV_2C19&SUBSYS_14741462", null)]
    [InlineData(@"ROOT\BasicDisplay\0000", null)]
    [InlineData(@"PCI\VEN_8086", null)]
    [InlineData(null, null)]
    public void Hardware_id_from_pnp(string? pnp, string? expected) => IntelGpus.HardwareIdFrom(pnp).ShouldBe(expected);

    [Fact]
    public void Choose_prefers_the_igcl_adapter()
    {
        var igpu = new IntelGpu("Intel(R) Graphics", @"PCI\VEN_8086&DEV_A780", "32.0.101.6629");
        var arc = new IntelGpu("Intel(R) Arc(TM) B580 Graphics", @"PCI\VEN_8086&DEV_E20B", "32.0.101.6629");
        IntelGpus.Choose([igpu, arc], "Intel(R) Arc(TM) B580 Graphics ").ShouldBe(arc);
        IntelGpus.Choose([igpu, arc], null).ShouldBe(igpu);
        IntelGpus.Choose([igpu, arc], "Something else").ShouldBe(igpu);
        IntelGpus.Choose([], null).ShouldBeNull();
    }

    [Theory]
    [InlineData(true, "AMD Ryzen 7 7800X3D 8-Core Processor", IntelDriverFamily.ArcAndCoreUltra)]
    [InlineData(false, "Intel(R) Core(TM) Ultra 9 275HX", IntelDriverFamily.ArcAndCoreUltra)]
    [InlineData(false, "Intel(R) Core(TM) Ultra 7 155H", IntelDriverFamily.ArcAndCoreUltra)]
    [InlineData(false, "13th Gen Intel(R) Core(TM) i7-13700K", IntelDriverFamily.Gen11To14)]
    [InlineData(false, "11th Gen Intel(R) Core(TM) i7-1165G7 @ 2.80GHz", IntelDriverFamily.Gen11To14)]
    [InlineData(false, "12th Gen Intel(R) Core(TM) i5-12400F", IntelDriverFamily.Gen11To14)]
    [InlineData(false, "Intel(R) Core(TM) 7 150U", IntelDriverFamily.Gen11To14)]
    [InlineData(false, "Intel(R) Core(TM) i7-10750H CPU @ 2.60GHz", IntelDriverFamily.Other)]
    [InlineData(false, "Intel(R) Core(TM) i7-1065G7 CPU @ 1.30GHz", IntelDriverFamily.Other)]
    [InlineData(false, "Intel(R) Core(TM) i7-8700K CPU @ 3.70GHz", IntelDriverFamily.Other)]
    [InlineData(false, "Intel(R) Pentium(R) Silver N5000", IntelDriverFamily.Other)]
    [InlineData(false, null, IntelDriverFamily.Other)]
    public void Family_follows_arc_or_cpu(bool isArc, string? cpu, IntelDriverFamily expected) =>
        IntelDriverPages.Family(isArc, cpu).ShouldBe(expected);

    [Fact]
    public void Every_family_has_an_intel_https_page()
    {
        foreach (var f in Enum.GetValues<IntelDriverFamily>())
        {
            var page = IntelDriverPages.Page(f);
            page.Scheme.ShouldBe(Uri.UriSchemeHttps);
            page.Host.ShouldBe("www.intel.com");
            IntelDriverPages.Describe(f).ShouldNotBeNullOrWhiteSpace();
        }
    }

    [Fact]
    public void Inf_ids_only_from_model_lines_ignoring_comments()
    {
        var ids = IntelInf.SupportedIds(
            "[Version]\nClass=Display\n; %old% = x, PCI\\VEN_8086&DEV_1111\n[Intel.NTamd64.10.0]\n" +
            "%iARL% = iARL_w10, PCI\\VEN_8086&DEV_7d67\n%iMTL% = iMTL_w10, PCI\\VEN_8086&DEV_7D55&SUBSYS_00011028\n" +
            "HKR,, PCI\\VEN_8086&DEV_2222\nPCI\\VEN_8086&DEV_3333\n");
        ids.ShouldBe([@"PCI\VEN_8086&DEV_7D67", @"PCI\VEN_8086&DEV_7D55"], ignoreOrder: true);
    }

    [Fact]
    public void Display_inf_detected_by_class()
    {
        IntelDriverPipeline.IsDisplayInf("[Version]\r\nClass = Display ; c\r\n").ShouldBeTrue();
        IntelDriverPipeline.IsDisplayInf("[Version]\nClass=Display\n").ShouldBeTrue();
        IntelDriverPipeline.IsDisplayInf("[Version]\nClass = Extension\n").ShouldBeFalse();
        IntelDriverPipeline.IsDisplayInf("; Class = Display\n").ShouldBeFalse();
    }

    [Fact]
    public void Install_switch_is_off_in_this_build() => IntelDriverSwitch.InstallEnabled.ShouldBeFalse();
}

public sealed class IntelDriverPipelineTests : IDisposable
{
    private const long GB = 1024L * 1024 * 1024;
    private readonly string _work = Path.Combine(Path.GetTempPath(), "apexrig-intelpipe-" + Guid.NewGuid().ToString("N"));
    private readonly FakeIntelSignature _signature = new();
    private readonly FakeIntelExtractor _extract = new();
    private readonly FakePnpUtil _pnp = new();
    private readonly FakeDiskSpace _disk = new();
    private readonly FakeRestorePoints _restore = new();
    private readonly MemoryJournal _journal = new();
    private readonly List<string> _secured = [];
    private readonly List<string> _launched = [];
    private readonly List<IntelDriverStep> _steps = [];

    private static readonly IntelGpu Gpu = new("Intel(R) Graphics", @"PCI\VEN_8086&DEV_7D67", "32.0.101.6629");

    public void Dispose()
    {
        if (Directory.Exists(_work)) Directory.Delete(_work, true);
    }

    private string Folder => Path.Combine(_work, "local");

    private IntelDriverPipeline Pipeline(bool installEnabled = false, int launchCode = 0)
    {
        var p = new IntelDriverPipeline(_signature, _extract, _pnp, _disk, _restore, _journal, _secured.Add,
            exe => { _launched.Add(exe); return Task.FromResult(launchCode); }, installEnabled);
        p.Progress += (step, _) => { if (_steps.Count == 0 || _steps[^1] != step) _steps.Add(step); };
        return p;
    }

    private string LocalFile(string name = "gfx_win_101.8132.exe")
    {
        Directory.CreateDirectory(_work);
        var f = Path.Combine(_work, name);
        File.WriteAllText(f, "intel package");
        return f;
    }

    private Task<IntelPrepared> Prepare(IntelDriverPipeline p, string? local = null) =>
        p.PrepareAsync(local ?? LocalFile(), Gpu, Folder, TestContext.Current.CancellationToken);

    [Fact]
    public async Task Prepare_checks_a_copy_and_finds_the_display_inf()
    {
        var local = LocalFile();
        var prepared = await Prepare(Pipeline(), local);
        prepared.Inf.ShouldEndWith(Path.Combine("Graphics", "iigd_dch.inf"));
        prepared.Package.ShouldStartWith(Folder);
        prepared.PackageVersion.ShouldBe(new Version(32, 0, 101, 8132));
        prepared.Comparison.ShouldBe(DriverComparison.Newer);
        prepared.Gpu.ShouldBe(Gpu);
        _steps.ShouldBe([IntelDriverStep.Space, IntelDriverStep.Copy, IntelDriverStep.Verify, IntelDriverStep.Extract,
            IntelDriverStep.FindDriver, IntelDriverStep.CheckGpu]);
        _secured.ShouldBe([Folder]);
        _signature.Checked.ShouldBe([prepared.Package]);   // the admin-only copy, never the user's file
        File.Exists(local).ShouldBeTrue();
    }

    [Theory]
    [InlineData("32.0.101.8132", DriverComparison.Same)]
    [InlineData("32.0.101.5000", DriverComparison.Older)]
    public async Task Comparison_with_installed(string packageVersion, DriverComparison expected)
    {
        _extract.DriverVer = packageVersion;
        var p = Pipeline();
        var prepared = await p.PrepareAsync(LocalFile(), Gpu with { DriverVersion = packageVersion == "32.0.101.8132" ? "32.0.101.8132" : "32.0.101.6629" },
            Folder, TestContext.Current.CancellationToken);
        prepared.Comparison.ShouldBe(expected);
    }

    [Fact]
    public async Task Wrong_signer_deletes_the_copy_and_never_extracts()
    {
        _signature.Rejected.Add("intel-driver.exe");
        var ex = await Should.ThrowAsync<InvalidOperationException>(() => Prepare(Pipeline()));
        ex.Message.ShouldContain("Intel Corporation");
        _extract.Calls.ShouldBe(0);
        File.Exists(Path.Combine(Folder, "intel-driver.exe")).ShouldBeFalse();
    }

    [Fact]
    public async Task Wrong_gpu_refused()
    {
        _extract.Ids = [@"PCI\VEN_8086&DEV_9A49"];
        (await Should.ThrowAsync<InvalidOperationException>(() => Prepare(Pipeline()))).Message.ShouldBe(IntelInf.WrongGpu);
        _steps[^1].ShouldBe(IntelDriverStep.CheckGpu);
    }

    [Fact]
    public async Task Non_display_inf_listing_the_gpu_is_not_enough()
    {
        _extract.Display = false;   // only the extension INF names DEV_7D67
        (await Should.ThrowAsync<InvalidOperationException>(() => Prepare(Pipeline()))).Message.ShouldContain("no Intel display driver");
    }

    [Fact]
    public async Task Low_space_refused_before_copy()
    {
        _disk.Free = 3 * GB;
        (await Should.ThrowAsync<InvalidOperationException>(() => Prepare(Pipeline()))).Message.ShouldContain("4 GB");
        _secured.ShouldBeEmpty();
        _signature.Checked.ShouldBeEmpty();
    }

    [Fact]
    public async Task Missing_file_refused()
    {
        var ex = await Should.ThrowAsync<InvalidOperationException>(() => Prepare(Pipeline(), Path.Combine(_work, "gone.exe")));
        ex.Message.ShouldContain("doesn't exist");
        _extract.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task Open_installer_takes_restore_point_journals_and_launches_the_checked_copy()
    {
        var p = Pipeline();
        var prepared = await Prepare(p);
        var r = await p.OpenIntelInstallerAsync(prepared, RestorePointChoice.Default, TestContext.Current.CancellationToken);
        r.Success.ShouldBeTrue(r.Message);
        _restore.Calls.Count.ShouldBe(1);
        _launched.ShouldBe([prepared.Package]);
        _signature.Checked.Count(f => f == prepared.Package).ShouldBe(2);   // re-checked just before it runs
        _journal.Entries.ShouldContain(e => e.Kind == JournalKind.Note && e.Detail!.Contains(IntelDriverPipeline.Recovery));
        _journal.Entries.Last().Kind.ShouldBe(JournalKind.BatchCompleted);
        _pnp.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task Open_installer_refuses_when_the_copy_is_no_longer_signed()
    {
        var p = Pipeline();
        var prepared = await Prepare(p);
        _signature.Rejected.Add("intel-driver.exe");
        var r = await p.OpenIntelInstallerAsync(prepared, RestorePointChoice.Default, TestContext.Current.CancellationToken);
        r.Success.ShouldBeFalse();
        _launched.ShouldBeEmpty();
        _restore.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task Open_installer_launch_failure_reported_and_journaled()
    {
        var p = Pipeline(launchCode: 1);
        var prepared = await Prepare(p);
        var r = await p.OpenIntelInstallerAsync(prepared, RestorePointChoice.Default, TestContext.Current.CancellationToken);
        r.Success.ShouldBeFalse();
        _journal.Entries.Last(e => e.Kind == JournalKind.BatchCompleted).Detail!.ShouldStartWith("failed");
    }

    [Fact]
    public async Task Blocked_restore_point_stops_before_launch()
    {
        _restore.DefaultOutcome = RestorePointOutcome.Disabled;
        var p = Pipeline();
        var prepared = await Prepare(p);
        var r = await p.OpenIntelInstallerAsync(prepared, RestorePointChoice.Default, TestContext.Current.CancellationToken);
        r.Success.ShouldBeFalse();
        r.RestorePointBlocked.ShouldNotBeNull();
        _launched.ShouldBeEmpty();
    }

    [Fact]
    public async Task Own_backup_proceeds_without_restore_point()
    {
        _restore.DefaultOutcome = RestorePointOutcome.Disabled;
        var p = Pipeline();
        var prepared = await Prepare(p);
        var r = await p.OpenIntelInstallerAsync(prepared, RestorePointChoice.OwnBackup, TestContext.Current.CancellationToken);
        r.Success.ShouldBeTrue(r.Message);
        _journal.Entries.ShouldContain(e => e.Kind == JournalKind.OwnBackupAcknowledged);
    }

    [Fact]
    public async Task Install_with_switch_off_throws_and_never_runs_pnputil()
    {
        var p = Pipeline(installEnabled: false);
        var prepared = await Prepare(p);
        await Should.ThrowAsync<InvalidOperationException>(() =>
            p.InstallAsync(prepared, RestorePointChoice.Default, TestContext.Current.CancellationToken));
        _pnp.Calls.ShouldBeEmpty();
        _restore.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task Install_adds_the_inf_with_restore_point_and_journal()
    {
        var p = Pipeline(installEnabled: true);
        var prepared = await Prepare(p);
        var r = await p.InstallAsync(prepared, RestorePointChoice.Default, TestContext.Current.CancellationToken);
        r.Success.ShouldBeTrue(r.Message);
        _pnp.Calls.ShouldBe(["add " + prepared.Inf]);
        _restore.Calls.Count.ShouldBe(1);
        _journal.Entries.ShouldContain(e => e.Kind == JournalKind.Note && e.Detail!.Contains(IntelDriverPipeline.Recovery));
    }

    [Theory]
    [InlineData(3010, true, true)]
    [InlineData(1, false, false)]
    public async Task Pnputil_codes(int code, bool success, bool reboot)
    {
        _pnp.AddResult = code;
        var p = Pipeline(installEnabled: true);
        var prepared = await Prepare(p);
        var r = await p.InstallAsync(prepared, RestorePointChoice.Default, TestContext.Current.CancellationToken);
        r.Success.ShouldBe(success);
        r.RebootNeeded.ShouldBe(reboot);
        if (!success) _journal.Entries.Last(e => e.Kind == JournalKind.BatchCompleted).Detail!.ShouldStartWith("failed");
    }

    [Fact]
    public async Task Unsigned_catalog_stops_install()
    {
        var p = Pipeline(installEnabled: true);
        var prepared = await Prepare(p);
        _signature.Rejected.Add("iigd_dch.cat");
        var r = await p.InstallAsync(prepared, RestorePointChoice.Default, TestContext.Current.CancellationToken);
        r.Success.ShouldBeFalse();
        _pnp.Calls.ShouldBeEmpty();
        _restore.Calls.ShouldBeEmpty();
    }
}
