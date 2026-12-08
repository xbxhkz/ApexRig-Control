using ApexRig.App.Amd;
using ApexRig.App.Tests.Apply;
using ApexRig.App.Tests.Presets;
using ApexRig.Core.AmdDriver;
using ApexRig.Core.NvidiaDriver.DeepClean;
using ApexRig.Core.Platform;
using ApexRig.Core.Tests.Fakes;

namespace ApexRig.App.Tests.Amd;

public sealed class AmdDriverViewModelTests : IDisposable
{
    private const string DGpu = @"PCI\VEN_1002&DEV_7550";
    private static readonly AmdRelease Release = new("25.11.1", new Uri("https://drivers.amd.com/drivers/x-adrenalin-25.11.1.exe"));
    private readonly TestWorld _w = new();
    private readonly FakeAmdCards _cards = new();
    private readonly FakeAmdSettings _amd = new();
    private readonly FakeLookup _lookup = new();
    private readonly FakePipeline _pipeline = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly FakeFiles _files = new();

    public AmdDriverViewModelTests() => _cards.Cards.Add(new AmdCard("AMD Radeon RX 9070 XT", DGpu, "32.0.21013.1000"));

    public void Dispose() => _w.Dispose();

    private AmdDriverViewModel Vm(bool installEnabled = false) =>
        new(_cards, _amd, _lookup, _pipeline, new FakeDiskSpace(), _dialogs, _files, _w.State, installEnabled);

    private static AmdPrepared Prepared(DriverComparison c = DriverComparison.Newer, bool adlx = true) =>
        new(@"C:\w", @"C:\w\extracted", @"C:\w\extracted\a.inf", @"C:\w\extracted\Setup.exe", new Version(32, 0, 22029, 1019), c, adlx,
            new AmdCard("AMD Radeon RX 9070 XT", DGpu, "32.0.21013.1000"));

    [Fact]
    public void Switch_off_shows_the_exact_warning()
    {
        var vm = Vm();
        vm.InstallEnabled.ShouldBeFalse();
        vm.InstallWarning.ShouldBe("Installing isn't switched on yet: ApexRig hasn't been tested on a Radeon card. Until it is, use AMD's " +
                                   "installer below — ApexRig has already checked it's AMD's and fits your card.");
    }

    [Fact]
    public async Task Install_commands_refuse_when_switched_off_even_if_executed_directly()
    {
        var vm = Vm();
        _pipeline.Next = Prepared();
        _lookup.Result = Release;
        await vm.FindNewestCommand.ExecuteAsync(null);
        await vm.PrepareCommand.ExecuteAsync(null);

        await vm.InstallDriverOnlyCommand.ExecuteAsync(null);
        await vm.InstallCleanCommand.ExecuteAsync(null);
        await vm.DeepCleanCommand.ExecuteAsync(null);

        _pipeline.Calls.ShouldBe(["prepare release 25.11.1"]);
        _dialogs.Critical.ShouldBeEmpty();
        vm.ResultText.ShouldBe(vm.InstallWarning);
        vm.InstallDriverOnlyCommand.CanExecute(null).ShouldBeFalse();
    }

    [Fact]
    public async Task Switch_on_install_runs_after_critical_confirm()
    {
        var vm = Vm(installEnabled: true);
        vm.InstallWarning.ShouldBeNull();
        _pipeline.Next = Prepared();
        await vm.UseLocalFileCommand.ExecuteAsync(null);   // no file picked: nothing happens
        _files.ExeResult = @"C:\Downloads\amd.exe";
        await vm.UseLocalFileCommand.ExecuteAsync(null);
        await vm.InstallCleanCommand.ExecuteAsync(null);
        _pipeline.Calls.ShouldBe([@"prepare local C:\Downloads\amd.exe", "install clean"]);
        _dialogs.Critical.Count.ShouldBe(1);
    }

    // ---- deleting the download (final review finding 3) ----

    private (AmdDriverViewModel Vm, string Run) VmWithDownload()
    {
        var root = Path.Combine(Directory.CreateTempSubdirectory("apexrig-amdvm").FullName, AmdDriverViewModel.FolderName);
        var run = Path.Combine(root, "local");
        Directory.CreateDirectory(Path.Combine(run, "extracted"));
        File.WriteAllText(Path.Combine(run, "local.exe"), "x");
        var vm = Vm();
        vm.WorkFolder = root;
        _files.ExeResult = @"C:\Downloads\amd.exe";
        return (vm, run);
    }

    [Fact]
    public async Task Download_can_be_deleted_after_prepare()
    {
        var (vm, run) = VmWithDownload();
        vm.CanDeleteWorkFolder.ShouldBeFalse();
        _pipeline.Next = Prepared();
        await vm.UseLocalFileCommand.ExecuteAsync(null);
        vm.CanDeleteWorkFolder.ShouldBeTrue();

        await vm.DeleteWorkFolderCommand.ExecuteAsync(null);

        _files.Confirms.ShouldBe(1);
        Directory.Exists(run).ShouldBeFalse();
        vm.CanDeleteWorkFolder.ShouldBeFalse();
        vm.Prepared.ShouldBeNull();   // nothing can run from deleted files
        vm.OpenAmdInstallerCommand.CanExecute(null).ShouldBeFalse();
    }

    [Fact]
    public async Task Download_can_be_deleted_after_a_failed_prepare()
    {
        var (vm, run) = VmWithDownload();
        _pipeline.Throw = new InvalidOperationException(AmdInf.WrongCard);
        await vm.UseLocalFileCommand.ExecuteAsync(null);
        vm.CanDeleteWorkFolder.ShouldBeTrue();
        await vm.DeleteWorkFolderCommand.ExecuteAsync(null);
        Directory.Exists(run).ShouldBeFalse();
    }

    [Fact]
    public async Task Declined_confirm_keeps_the_download()
    {
        var (vm, run) = VmWithDownload();
        _pipeline.Next = Prepared();
        await vm.UseLocalFileCommand.ExecuteAsync(null);
        _files.ConfirmResult = false;
        await vm.DeleteWorkFolderCommand.ExecuteAsync(null);
        Directory.Exists(run).ShouldBeTrue();
        vm.CanDeleteWorkFolder.ShouldBeTrue();
    }

    [Fact]
    public async Task Download_with_a_deep_clean_in_progress_is_kept()
    {
        var (vm, run) = VmWithDownload();
        File.WriteAllText(Path.Combine(run, DeepCleanStateFile.FileName), "{}");
        _pipeline.Next = Prepared();
        await vm.UseLocalFileCommand.ExecuteAsync(null);
        await vm.DeleteWorkFolderCommand.ExecuteAsync(null);
        Directory.Exists(run).ShouldBeTrue();
        _files.Confirms.ShouldBe(0);
    }

    [Fact]
    public async Task Open_installer_needs_a_prepared_package()
    {
        var vm = Vm();
        vm.OpenAmdInstallerCommand.CanExecute(null).ShouldBeFalse();
        _pipeline.Next = Prepared();
        _files.ExeResult = @"C:\Downloads\amd.exe";
        await vm.UseLocalFileCommand.ExecuteAsync(null);
        vm.OpenAmdInstallerCommand.CanExecute(null).ShouldBeTrue();
        await vm.OpenAmdInstallerCommand.ExecuteAsync(null);
        _pipeline.Calls[^1].ShouldBe("open installer");
        vm.ResultIsError.ShouldBeFalse();
    }

    [Fact]
    public async Task Blocked_restore_point_asks_and_retries_with_the_choice()
    {
        var vm = Vm();
        _pipeline.Next = Prepared();
        _files.ExeResult = @"C:\Downloads\amd.exe";
        await vm.UseLocalFileCommand.ExecuteAsync(null);
        _pipeline.BlockOnce = true;
        _dialogs.BlockedAnswers.Enqueue(RestorePointChoice.EnableSystemRestore);
        await vm.OpenAmdInstallerCommand.ExecuteAsync(null);
        _pipeline.Choices.ShouldBe([RestorePointChoice.Default, RestorePointChoice.EnableSystemRestore]);
    }

    [Fact]
    public async Task Use_local_file_prepares_that_file()
    {
        var vm = Vm();
        _pipeline.Next = Prepared();
        _files.ExeResult = @"C:\Downloads\whql-amd-software-adrenalin-edition-25.11.1.exe";
        await vm.UseLocalFileCommand.ExecuteAsync(null);
        _pipeline.Calls.ShouldBe([@"prepare local C:\Downloads\whql-amd-software-adrenalin-edition-25.11.1.exe"]);
        vm.Prepared.ShouldNotBeNull();
    }

    [Fact]
    public async Task Wrong_card_message_is_shown()
    {
        var vm = Vm();
        _pipeline.Throw = new InvalidOperationException(AmdInf.WrongCard);
        _files.ExeResult = @"C:\Downloads\amd.exe";
        await vm.UseLocalFileCommand.ExecuteAsync(null);
        vm.ResultText.ShouldBe(AmdInf.WrongCard);
        vm.ResultIsError.ShouldBeTrue();
        vm.Prepared.ShouldBeNull();
    }

    [Fact]
    public async Task Lookup_failure_points_to_a_local_file()
    {
        var vm = Vm();
        _lookup.Result = null;
        await vm.FindNewestCommand.ExecuteAsync(null);
        vm.ReleaseStatus.ShouldBe(AmdDriverViewModel.NotFound);
        vm.PrepareCommand.CanExecute(null).ShouldBeFalse();
    }

    [Theory]
    [InlineData(DriverComparison.Newer, "Newer than yours")]
    [InlineData(DriverComparison.Same, "Same as yours")]
    [InlineData(DriverComparison.Older, "Older than yours")]
    public async Task Comparison_text(DriverComparison c, string text)
    {
        var vm = Vm();
        _pipeline.Next = Prepared(c);
        _files.ExeResult = @"C:\Downloads\amd.exe";
        await vm.UseLocalFileCommand.ExecuteAsync(null);
        vm.ComparisonText.ShouldBe(text);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Adlx_warning_when_package_lacks_it(bool adlx, bool warned)
    {
        var vm = Vm();
        _pipeline.Next = Prepared(adlx: adlx);
        _files.ExeResult = @"C:\Downloads\amd.exe";
        await vm.UseLocalFileCommand.ExecuteAsync(null);
        (vm.DriverOnlyAdlxWarning is not null).ShouldBe(warned);
    }

    [Fact]
    public void Tab_opened_looks_up_once()
    {
        var vm = Vm();
        _lookup.Result = Release;
        vm.TabOpened();
        vm.TabOpened();
        _lookup.Calls.ShouldBe(1);
        vm.Release.ShouldBe(Release);
    }

    [Fact]
    public void No_amd_card_is_unavailable()
    {
        _cards.Cards.Clear();
        var vm = Vm();
        vm.IsAvailable.ShouldBeFalse();
        vm.PrepareCommand.CanExecute(null).ShouldBeFalse();
    }

    // ---- fakes ----

    private sealed class FakeLookup : IAmdDriverLookup
    {
        public AmdRelease? Result;
        public int Calls;

        public Task<AmdRelease?> NewestAsync(CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(Result);
        }
    }

    private sealed class FakePipeline : IAmdDriverPipeline
    {
        public List<string> Calls { get; } = [];
        public List<RestorePointChoice> Choices { get; } = [];
        public AmdPrepared? Next;
        public Exception? Throw;
        public bool BlockOnce;

        public event Action<AmdDriverStep, string>? Progress;

        public Task<AmdPrepared> PrepareAsync(AmdRelease? release, string? localFile, AmdCard card, string workFolder, CancellationToken ct)
        {
            Calls.Add(release is not null ? $"prepare release {release.Version}" : $"prepare local {localFile}");
            Progress?.Invoke(AmdDriverStep.Verify, "Checking AMD's signature");
            if (Throw is not null) throw Throw;
            return Task.FromResult(Next!);
        }

        private Task<AmdDriverResult> Result(string call, RestorePointChoice rp)
        {
            Calls.Add(call);
            Choices.Add(rp);
            if (BlockOnce)
            {
                BlockOnce = false;
                return Task.FromResult(new AmdDriverResult(false, false, "no restore point",
                    new RestorePointResult(RestorePointOutcome.Disabled, null)));
            }
            return Task.FromResult(new AmdDriverResult(true, false, "done"));
        }

        public Task<AmdDriverResult> OpenAmdInstallerAsync(AmdPrepared p, RestorePointChoice rp, CancellationToken ct) => Result("open installer", rp);
        public Task<AmdDriverResult> InstallAsync(AmdPrepared p, bool clean, RestorePointChoice rp, CancellationToken ct) =>
            Result(clean ? "install clean" : "install driver only", rp);
        public Task<AmdDriverResult> DeepCleanAsync(AmdPrepared p, IReadOnlyList<AmdCard> allCards, DeepCleanLaunch deepClean,
            RestorePointChoice rp, bool suspendBitLocker, CancellationToken ct) => Result("deep clean", rp);
    }
}
