using ApexRig.Core.AmdDriver;
using ApexRig.Core.Journal;
using ApexRig.Core.Platform;
using ApexRig.Core.Tests.Fakes;

namespace ApexRig.Core.Tests.AmdDriver;

public sealed class AmdDriverPipelineTests : IDisposable
{
    private const long GB = 1024L * 1024 * 1024;
    private const string DGpu = @"PCI\VEN_1002&DEV_7550";
    private const string IGpu = @"PCI\VEN_1002&DEV_164E";
    private readonly string _work = Path.Combine(Path.GetTempPath(), "apexrig-amdpipe-" + Guid.NewGuid().ToString("N"));
    private readonly FakeAmdDownloader _download = new();
    private readonly FakeAmdSignature _signature = new();
    private readonly FakeAmdExtractor _extract = new();
    private readonly FakePnpUtil _pnp = new();
    private readonly FakeAmdDriverStore _store = new();
    private readonly FakeDiskSpace _disk = new();
    private readonly FakeRestorePoints _restore = new();
    private readonly MemoryJournal _journal = new();
    private readonly List<string> _secured = [];
    private readonly List<string> _launched = [];
    private readonly List<AmdDriverStep> _steps = [];

    private static readonly AmdRelease Release = new("25.11.1", new Uri("https://drivers.amd.com/drivers/whql-amd-software-adrenalin-edition-25.11.1-win11.exe"));
    private static readonly AmdCard Card = new("AMD Radeon RX 9070 XT", DGpu, "32.0.21013.1000");

    public void Dispose()
    {
        if (Directory.Exists(_work)) Directory.Delete(_work, true);
    }

    private AmdDriverPipeline Pipeline(bool installEnabled = false, int launchCode = 0)
    {
        var p = new AmdDriverPipeline(_download, _signature, _extract, _pnp, _store, _disk, _restore, _journal, _secured.Add,
            exe => { _launched.Add(exe); return Task.FromResult(launchCode); }, installEnabled);
        p.Progress += (step, _) => { if (_steps.Count == 0 || _steps[^1] != step) _steps.Add(step); };
        return p;
    }

    private Task<AmdPrepared> Prepare(AmdDriverPipeline p, string? local = null) =>
        p.PrepareAsync(local is null ? Release : null, local, Card, Path.Combine(_work, "25.11.1"), TestContext.Current.CancellationToken);

    [Fact]
    public async Task Prepare_finds_display_inf_setup_and_version()
    {
        var prepared = await Prepare(Pipeline());
        prepared.Inf.ShouldEndWith(Path.Combine("WT6A_INF", "u0412345.inf"));
        prepared.SetupExe.ShouldEndWith("Setup.exe");
        prepared.PackageVersion.ShouldBe(new Version(32, 0, 22029, 1019));
        prepared.Comparison.ShouldBe(DriverComparison.Newer);
        prepared.Card.ShouldBe(Card);
        _steps.ShouldBe([AmdDriverStep.Space, AmdDriverStep.Download, AmdDriverStep.Verify, AmdDriverStep.Extract,
            AmdDriverStep.FindDriver, AmdDriverStep.CheckCard]);
        _secured.ShouldBe([Path.Combine(_work, "25.11.1")]);
    }

    [Fact]
    public async Task Wrong_signer_refused_before_extract()
    {
        _signature.Rejected.Add("25.11.1.exe");
        var ex = await Should.ThrowAsync<InvalidOperationException>(() => Prepare(Pipeline()));
        ex.Message.ShouldContain("Advanced Micro Devices");
        _extract.Calls.ShouldBe(0);
        File.Exists(Path.Combine(_work, "25.11.1", "25.11.1.exe")).ShouldBeFalse();
    }

    [Fact]
    public async Task Wrong_card_refused_with_separate_branch_message()
    {
        _extract.Ids = [@"PCI\VEN_1002&DEV_73BF"];
        (await Should.ThrowAsync<InvalidOperationException>(() => Prepare(Pipeline()))).Message.ShouldBe(AmdInf.WrongCard);
        _steps[^1].ShouldBe(AmdDriverStep.CheckCard);
    }

    [Fact]
    public async Task Low_space_refused_before_download()
    {
        _disk.Free = 5 * GB;
        (await Should.ThrowAsync<InvalidOperationException>(() => Prepare(Pipeline()))).Message.ShouldContain("6 GB");
        _download.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task Cancelled_download_never_extracts()
    {
        _download.Cancel = true;
        await Should.ThrowAsync<OperationCanceledException>(() => Prepare(Pipeline()));
        _extract.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task Local_file_goes_through_verify_extract_and_card_checks()
    {
        Directory.CreateDirectory(_work);
        var local = Path.Combine(_work, "downloaded.exe");
        File.WriteAllText(local, "amd package");
        var prepared = await Prepare(Pipeline(), local);
        _download.Calls.ShouldBe(0);
        _steps.ShouldBe([AmdDriverStep.Space, AmdDriverStep.Download, AmdDriverStep.Verify, AmdDriverStep.Extract,
            AmdDriverStep.FindDriver, AmdDriverStep.CheckCard]);
        _signature.Checked.ShouldContain(f => f.StartsWith(Path.Combine(_work, "25.11.1")));   // the admin-only copy is what's checked
        prepared.Inf.ShouldNotBeNullOrEmpty();
        File.Exists(local).ShouldBeTrue();   // the user's own file is left alone
    }

    [Fact]
    public async Task Local_file_with_wrong_signer_refused()
    {
        Directory.CreateDirectory(_work);
        var local = Path.Combine(_work, "fake.exe");
        File.WriteAllText(local, "not amd");
        _signature.Rejected.Add("fake.exe");
        _signature.Rejected.Add("local.exe");
        await Should.ThrowAsync<InvalidOperationException>(() => Prepare(Pipeline(), local));
        _extract.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task Exactly_one_source_required() =>
        await Should.ThrowAsync<ArgumentException>(() =>
            Pipeline().PrepareAsync(null, null, Card, _work, TestContext.Current.CancellationToken));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Has_adlx_follows_package(bool adlx)
    {
        _extract.Adlx = adlx;
        (await Prepare(Pipeline())).HasAdlx.ShouldBe(adlx);
    }

    [Fact]
    public async Task Install_with_switch_off_throws_and_never_runs_pnputil()
    {
        var p = Pipeline(installEnabled: false);
        var prepared = await Prepare(p);
        await Should.ThrowAsync<InvalidOperationException>(() =>
            p.InstallAsync(prepared, clean: true, RestorePointChoice.Default, TestContext.Current.CancellationToken));
        _pnp.Calls.ShouldBeEmpty();
        _restore.Calls.ShouldBeEmpty();
    }

    [Fact]
    public void Install_switch_is_off_in_this_build() => AmdDriverSwitch.InstallEnabled.ShouldBeFalse();

    [Fact]
    public async Task Clean_install_removes_only_packages_bound_to_this_card_alone()
    {
        _store.Packages.Add(("oem10.inf", [DGpu]));
        _store.Packages.Add(("oem11.inf", [DGpu, IGpu]));
        _store.Packages.Add(("oem12.inf", [IGpu]));
        _store.Packages.Add(("oem13.inf", []));
        var p = Pipeline(installEnabled: true);
        var prepared = await Prepare(p);

        var r = await p.InstallAsync(prepared, clean: true, RestorePointChoice.Default, TestContext.Current.CancellationToken);

        r.Success.ShouldBeTrue(r.Message);
        _pnp.Calls.ShouldBe(["delete oem10.inf", "add " + prepared.Inf]);
        _restore.Calls.Count.ShouldBe(1);
        _journal.Entries.ShouldContain(e => e.Kind == JournalKind.Note && e.Detail!.Contains(AmdDriverPipeline.Recovery));
    }

    [Fact]
    public async Task Keep_settings_install_removes_nothing()
    {
        _store.Packages.Add(("oem10.inf", [DGpu]));
        var p = Pipeline(installEnabled: true);
        var prepared = await Prepare(p);
        (await p.InstallAsync(prepared, clean: false, RestorePointChoice.Default, TestContext.Current.CancellationToken)).Success.ShouldBeTrue();
        _pnp.Calls.ShouldBe(["add " + prepared.Inf]);
    }

    [Fact]
    public async Task Pnputil_add_failure_reported_and_journaled()
    {
        _pnp.AddResult = 1;
        var p = Pipeline(installEnabled: true);
        var prepared = await Prepare(p);
        var r = await p.InstallAsync(prepared, clean: false, RestorePointChoice.Default, TestContext.Current.CancellationToken);
        r.Success.ShouldBeFalse();
        r.Message.ShouldContain("1");
        _journal.Entries.Last(e => e.Kind == JournalKind.BatchCompleted).Detail!.ShouldStartWith("failed");
    }

    [Fact]
    public async Task Reboot_code_reported()
    {
        _pnp.AddResult = 3010;
        var p = Pipeline(installEnabled: true);
        var prepared = await Prepare(p);
        var r = await p.InstallAsync(prepared, clean: false, RestorePointChoice.Default, TestContext.Current.CancellationToken);
        r.Success.ShouldBeTrue();
        r.RebootNeeded.ShouldBeTrue();
    }

    [Fact]
    public async Task Blocked_restore_point_stops_before_pnputil()
    {
        _restore.DefaultOutcome = RestorePointOutcome.Disabled;
        var p = Pipeline(installEnabled: true);
        var prepared = await Prepare(p);
        var r = await p.InstallAsync(prepared, clean: true, RestorePointChoice.Default, TestContext.Current.CancellationToken);
        r.Success.ShouldBeFalse();
        r.RestorePointBlocked.ShouldNotBeNull();
        _pnp.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task Unsigned_catalog_stops_install()
    {
        var p = Pipeline(installEnabled: true);
        var prepared = await Prepare(p);
        _signature.Rejected.Add("u0412345.cat");
        var r = await p.InstallAsync(prepared, clean: true, RestorePointChoice.Default, TestContext.Current.CancellationToken);
        r.Success.ShouldBeFalse();
        _pnp.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task Open_installer_takes_restore_point_journals_and_launches_setup()
    {
        var p = Pipeline();
        var prepared = await Prepare(p);
        var r = await p.OpenAmdInstallerAsync(prepared, RestorePointChoice.Default, TestContext.Current.CancellationToken);
        r.Success.ShouldBeTrue(r.Message);
        _restore.Calls.Count.ShouldBe(1);
        _launched.ShouldBe([prepared.SetupExe]);
        _signature.Checked.ShouldContain(prepared.SetupExe);
        _journal.Entries.ShouldContain(e => e.Kind == JournalKind.Note && e.Detail!.Contains(AmdDriverPipeline.Recovery));
        _pnp.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task Open_installer_refuses_when_setup_no_longer_signed()
    {
        var p = Pipeline();
        var prepared = await Prepare(p);
        _signature.Rejected.Add("Setup.exe");
        var r = await p.OpenAmdInstallerAsync(prepared, RestorePointChoice.Default, TestContext.Current.CancellationToken);
        r.Success.ShouldBeFalse();
        _launched.ShouldBeEmpty();
        _restore.Calls.ShouldBeEmpty();
    }
}
