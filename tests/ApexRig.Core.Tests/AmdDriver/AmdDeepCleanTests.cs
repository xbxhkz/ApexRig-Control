using ApexRig.Core.AmdDriver;
using ApexRig.Core.Journal;
using ApexRig.Core.NvidiaDriver;
using ApexRig.Core.NvidiaDriver.DeepClean;
using ApexRig.Core.Platform;
using ApexRig.Core.Tests.Fakes;

namespace ApexRig.Core.Tests.AmdDriver;

public sealed class AmdDeepCleanTests : IDisposable
{
    private const string DGpu = @"PCI\VEN_1002&DEV_7550";
    private const string IGpu = @"PCI\VEN_1002&DEV_164E";
    private const string AmdSigner = "CN=\"Advanced Micro Devices, Inc.\", O=\"Advanced Micro Devices, Inc.\", C=US";
    private const string NvSigner = "CN=NVIDIA Corporation, O=NVIDIA Corporation, C=US";
    private readonly string _work = Path.Combine(Path.GetTempPath(), "apexrig-amddc-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _calls = [];
    private readonly FakeAmdSignature _signature = new();
    private readonly FakePnpUtil _pnp = new();
    private readonly MemoryJournal _journal = new();
    private static readonly AmdCard Card = new("AMD Radeon RX 9070 XT", DGpu, "32.0.21013.1000");
    private static readonly AmdCard Igpu = new("AMD Radeon(TM) Graphics", IGpu, "31.0.1.1");

    public void Dispose()
    {
        if (Directory.Exists(_work)) Directory.Delete(_work, true);
    }

    // ---- runner with an AMD state ----

    private string StatePath => Path.Combine(_work, DeepCleanStateFile.FileName);
    private string Extracted => Path.Combine(_work, "extracted");
    private const string RelInf = @"Packages\Drivers\Display\WT6A_INF\u0412345.inf";

    private void WriteAmdState(DeepCleanStage stage)
    {
        new FakeAmdExtractor().ExtractAsync("pkg", Extracted, CancellationToken.None).GetAwaiter().GetResult();
        DeepCleanStateFile.Write(StatePath, new DeepCleanState(1, Guid.NewGuid(), "32.0.22029.1019", [RelInf], _work, Extracted,
            Path.Combine(_work, "ApexRig.exe"), stage, false, null, [], DateTimeOffset.UtcNow, DeepCleanVendorKind.Amd));
    }

    private DeepCleanRunner Runner(params IDeepCleanFinish[] finishes) =>
        new(new SafeBoot(_calls), new Service(_calls), new Platform(_calls), finishes, _journal, TimeProvider.System);

    private NvidiaFinish Nvidia() => new(new NvInstaller(_calls), new NvSignatureOk(), new NoCaches(), _journal, TimeProvider.System);

    [Fact]
    public async Task Amd_state_runs_the_amd_finish_and_skips_nvidia_packages()
    {
        WriteAmdState(DeepCleanStage.Staged);
        await Runner(Nvidia(), new AmdDeepCleanFinish(_signature, _pnp)).RunAsync(StatePath, TestContext.Current.CancellationToken);

        _calls.ShouldNotContain(c => c.StartsWith("nv.uninstall"));
        _calls.ShouldContain("inventory AMD");
        _calls.ShouldContain(@"device.remove PCI\VEN_1002&DEV_7550\1");
        _calls.ShouldNotContain(@"device.remove PCI\VEN_10DE&DEV_2C19\1");
        _calls.ShouldContain("driver.delete oem40.inf AMD");
        _calls.ShouldNotContain(c => c.StartsWith("driver.delete oem5.inf"));
        _calls.ShouldContain("leftovers AMD");
        _pnp.Calls.ShouldBe(["add " + Path.Combine(Extracted, RelInf)]);
        var s = DeepCleanStateFile.Read(StatePath, out var error, Path.Combine(_work, "ApexRig.exe"));
        s.ShouldNotBeNull(error);
        s.Stage.ShouldBe(DeepCleanStage.Done, s.Message);
    }

    [Fact]
    public async Task Amd_finish_refuses_an_inf_outside_the_package()
    {
        WriteAmdState(DeepCleanStage.Installing);
        // A real, catalog-signed INF just outside the package: only the containment check stops it.
        File.WriteAllText(Path.Combine(_work, "evil.inf"), "[Version]\nClass = Display\n");
        File.WriteAllText(Path.Combine(_work, "evil.cat"), "catalog");
        var s = DeepCleanStateFile.Read(StatePath, out _, Path.Combine(_work, "ApexRig.exe"))!;
        DeepCleanStateFile.Write(StatePath, s with { Keep = [@"..\evil.inf"] });
        await Runner(new AmdDeepCleanFinish(_signature, _pnp)).RunAsync(StatePath, TestContext.Current.CancellationToken);
        _pnp.Calls.ShouldBeEmpty();
        DeepCleanStateFile.Read(StatePath, out _, Path.Combine(_work, "ApexRig.exe"))!.Stage.ShouldBe(DeepCleanStage.Failed);
    }

    [Fact]
    public async Task Vendor_without_a_finish_stops_safely()
    {
        WriteAmdState(DeepCleanStage.Staged);
        await Runner(Nvidia()).RunAsync(StatePath, TestContext.Current.CancellationToken);
        _calls.ShouldBe(["safeboot.clear", "service.unregister"]);
        _pnp.Calls.ShouldBeEmpty();
    }

    // ---- pipeline: staging an AMD deep clean ----

    private readonly FakePreflight _preflight = new();

    private AmdDriverPipeline Pipeline(bool deepCleanEnabled) =>
        new(new FakeAmdDownloader(), _signature, new FakeAmdExtractor(), _pnp, new FakeAmdDriverStore(), new FakeDiskSpace(),
            new FakeRestorePoints(), _journal, _ => { }, _ => Task.FromResult(0), installEnabled: true, deepCleanEnabled: deepCleanEnabled);

    private async Task<(AmdDriverPipeline, AmdPrepared)> Prepared(bool deepCleanEnabled = true)
    {
        var p = Pipeline(deepCleanEnabled);
        var prepared = await p.PrepareAsync(new AmdRelease("25.11.1", new Uri("https://drivers.amd.com/drivers/x-adrenalin-25.11.1.exe")),
            null, Card, Path.Combine(_work, "25.11.1"), TestContext.Current.CancellationToken);
        return (p, prepared);
    }

    private DeepCleanLaunch Launch => new(_preflight, @"C:\Apps\ApexRig-Control.exe", false);

    [Fact]
    public async Task Deep_clean_refused_with_switch_off()
    {
        var (p, prepared) = await Prepared(deepCleanEnabled: false);
        await Should.ThrowAsync<InvalidOperationException>(() =>
            p.DeepCleanAsync(prepared, [Card], Launch, RestorePointChoice.Default, false, TestContext.Current.CancellationToken));
        _preflight.Launched.ShouldBeEmpty();
    }

    [Fact]
    public void Deep_clean_switch_is_off_in_this_build() => AmdDriverSwitch.DeepCleanEnabled.ShouldBeFalse();

    [Fact]
    public async Task Deep_clean_refused_when_igpu_unsupported()
    {
        var (p, prepared) = await Prepared();
        var r = await p.DeepCleanAsync(prepared, [Card, Igpu], Launch, RestorePointChoice.Default, false, TestContext.Current.CancellationToken);
        r.Success.ShouldBeFalse();
        r.Message.ShouldStartWith(AmdDriverPipeline.OtherCard);
        _preflight.Launched.ShouldBeEmpty();
        _preflight.Checks.ShouldBe(0);
    }

    [Fact]
    public async Task Deep_clean_staged_when_every_amd_device_is_supported()
    {
        var p = new AmdDriverPipeline(new FakeAmdDownloader(), _signature, new FakeAmdExtractor { Ids = [DGpu, IGpu] }, _pnp,
            new FakeAmdDriverStore(), new FakeDiskSpace(), new FakeRestorePoints(), _journal, _ => { }, _ => Task.FromResult(0),
            installEnabled: true, deepCleanEnabled: true);
        var prepared = await p.PrepareAsync(new AmdRelease("25.11.1", new Uri("https://drivers.amd.com/drivers/x-adrenalin-25.11.1.exe")),
            null, Card, Path.Combine(_work, "25.11.1"), TestContext.Current.CancellationToken);

        var r = await p.DeepCleanAsync(prepared, [Card, Igpu], Launch, RestorePointChoice.Default, true, TestContext.Current.CancellationToken);

        r.Success.ShouldBeTrue(r.Message);
        var (request, bitLocker) = _preflight.Launched.ShouldHaveSingleItem();
        request.Vendor.ShouldBe(DeepCleanVendorKind.Amd);
        request.Keep.ShouldBe([RelInf]);
        request.Extracted.ShouldBe(prepared.Extracted);
        bitLocker.ShouldBeTrue();
        _pnp.Calls.ShouldBeEmpty();   // nothing installed in this session: the boot service does it
        _journal.Entries.ShouldContain(e => e.Kind == JournalKind.BatchCompleted && e.Detail == "handed over to the deep clean");
    }

    // ---- fakes ----

    private sealed class FakePreflight : IDeepCleanPreflight
    {
        public int Checks;
        public List<(DeepCleanRequest Request, bool BitLocker)> Launched { get; } = [];

        public PreflightRefusal Check()
        {
            Checks++;
            return PreflightRefusal.None;
        }

        public DeepCleanState? Launch(DeepCleanRequest request, Func<bool> askBitLocker, string appExe, bool portable)
        {
            Launched.Add((request, askBitLocker()));
            return new DeepCleanState(1, Guid.NewGuid(), request.ReleaseVersion, request.Keep, request.WorkFolder, request.Extracted, appExe,
                DeepCleanStage.Staged, false, null, [], DateTimeOffset.UtcNow, request.Vendor);
        }
    }

    private sealed class SafeBoot(List<string> calls) : ISafeBoot
    {
        public bool IsSafeMode => false;
        public void EnableMinimal() => calls.Add("safeboot.enable");
        public void Clear() => calls.Add("safeboot.clear");
    }

    private sealed class Service(List<string> calls) : IDeepCleanService
    {
        public void Register(string stagedExe, string statePath) => calls.Add("service.register");
        public void Unregister() => calls.Add("service.unregister");
    }

    private sealed class Platform(List<string> calls) : IDeepCleanPlatform
    {
        public DeepCleanInventory Inventory(DeepCleanVendor vendor)
        {
            calls.Add("inventory " + vendor.Name);
            return new DeepCleanInventory(vendor.Kind == DeepCleanVendorKind.Nvidia ? ["Display.Driver"] : [],
                [new PnpDevice(@"PCI\VEN_10DE&DEV_2C19\1", "Display"), new PnpDevice(@"PCI\VEN_1002&DEV_7550\1", "Display"),
                 new PnpDevice(@"PCI\VEN_1022&DEV_14D8\1", "System")],
                [new StoreDriver("oem5.inf", "NVIDIA", "Display", NvSigner),
                 new StoreDriver("oem40.inf", "Advanced Micro Devices, Inc.", "Display", AmdSigner),
                 new StoreDriver("oem41.inf", "Advanced Micro Devices, Inc.", "System", AmdSigner)],
                ["NvContainerLocalSystem", "amdfendr"], []);
        }

        public bool RemoveDevice(string id)
        {
            calls.Add("device.remove " + id);
            return true;
        }

        public bool DeleteDriver(string oemInf, DeepCleanVendor vendor)
        {
            calls.Add($"driver.delete {oemInf} {vendor.Name}");
            return true;
        }

        public IReadOnlyList<string> RemoveLeftovers(DeepCleanPlan plan, DeepCleanVendor vendor)
        {
            calls.Add("leftovers " + vendor.Name);
            return [];
        }

        public void Restart() => calls.Add("restart");
        public void DeleteOnReboot(string path) => calls.Add("deleteOnReboot");
    }

    private sealed class NvInstaller(List<string> calls) : IDriverInstaller
    {
        public Task<int> InstallAsync(string root, bool clean, CancellationToken ct)
        {
            calls.Add("nv.install");
            return Task.FromResult(0);
        }

        public IReadOnlyList<string> InstalledPackages() => ["Display.Driver"];

        public Task<bool> UninstallAsync(string package, CancellationToken ct)
        {
            calls.Add("nv.uninstall " + package);
            return Task.FromResult(true);
        }

        public string LogFolder => @"C:\logs";
    }

    private sealed class NvSignatureOk : INvidiaSignature
    {
        public bool IsSignedByNvidia(string file) => true;
    }

    private sealed class NoCaches : IShaderCaches
    {
        public CacheClearResult Clear(bool allUsers) => new(0, [], false);
    }
}
