using ApexRig.App.Intel;
using ApexRig.App.Tests.Apply;
using ApexRig.App.Tests.Presets;
using ApexRig.Core.AmdDriver;
using ApexRig.Core.IntelDriver;
using ApexRig.Core.Platform;
using ApexRig.Core.Tests.Fakes;

namespace ApexRig.App.Tests.Intel;

public sealed class IntelDriverViewModelTests : IDisposable
{
    private const string IGpuId = @"PCI\VEN_8086&DEV_7D67";
    private const string ArcId = @"PCI\VEN_8086&DEV_E20B";
    private static readonly IntelGpu IGpu = new("Intel(R) Graphics", IGpuId, "32.0.101.6629");
    private static readonly IntelGpu Arc = new("Intel(R) Arc(TM) B580 Graphics", ArcId, "32.0.101.6629");
    private readonly TestWorld _w = new();
    private readonly FakeIntelSettings _intel = new();
    private readonly FakeIntelDriverPipeline _pipeline = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly FakeFiles _files = new();
    private readonly List<Uri> _opened = [];

    public void Dispose() => _w.Dispose();

    private IntelDriverViewModel Vm(bool installEnabled = false, string cpu = "Intel(R) Core(TM) Ultra 9 275HX", params IntelGpu[] gpus) =>
        new(new FakeIntelGpuInfo(gpus.Length == 0 ? [IGpu] : gpus), _intel, id => id == ArcId, cpu, _pipeline, new FakeDiskSpace(),
            _dialogs, _files, _w.State, _opened.Add, installEnabled);

    private static IntelPrepared Prepared(IntelGpu? gpu = null, DriverComparison c = DriverComparison.Newer) =>
        new(@"C:\w", @"C:\w\intel-driver.exe", @"C:\w\extracted", @"C:\w\extracted\Graphics\iigd_dch.inf", new Version(32, 0, 101, 8132), c,
            gpu ?? IGpu);

    private async Task<IntelDriverViewModel> PreparedVm(bool installEnabled = false)
    {
        var vm = Vm(installEnabled);
        _pipeline.Prepared = Prepared();
        _files.ExeResult = @"C:\Downloads\gfx_win_101.8132.exe";
        await vm.UseLocalFileCommand.ExecuteAsync(null);
        return vm;
    }

    [Fact]
    public void Shows_the_gpu_and_its_driver()
    {
        var vm = Vm();
        vm.IsAvailable.ShouldBeTrue();
        vm.GpuName.ShouldBe("Intel(R) Graphics");
        vm.InstalledVersion.ShouldBe("32.0.101.6629");
        vm.Family.ShouldBe(IntelDriverFamily.ArcAndCoreUltra);
    }

    [Fact]
    public void No_intel_gpu_means_nothing_to_do()
    {
        var vm = new IntelDriverViewModel(new FakeIntelGpuInfo(), _intel, _ => false, "", _pipeline, new FakeDiskSpace(), _dialogs, _files,
            _w.State, _opened.Add);
        vm.IsAvailable.ShouldBeFalse();
        vm.UseLocalFileCommand.CanExecute(null).ShouldBeFalse();
    }

    [Fact]
    public void Gpu_is_the_one_igcl_drives()
    {
        _intel.AdapterName = Arc.Name;
        var vm = Vm(gpus: [IGpu, Arc]);
        vm.Gpu.ShouldBe(Arc);
        vm.Family.ShouldBe(IntelDriverFamily.ArcAndCoreUltra);
    }

    [Theory]
    [InlineData("Intel(R) Core(TM) Ultra 9 275HX", "785597")]
    [InlineData("13th Gen Intel(R) Core(TM) i7-13700K", "864990")]
    [InlineData("Intel(R) Core(TM) i7-8700K CPU @ 3.70GHz", "detect")]
    public void Download_page_follows_the_family(string cpu, string pagePart)
    {
        var vm = Vm(cpu: cpu);
        vm.OpenDownloadPageCommand.Execute(null);
        _opened.ShouldHaveSingleItem().AbsoluteUri.ShouldContain(pagePart);
        vm.Log.ShouldContain("Use a file I downloaded");
    }

    [Fact]
    public void Browser_failure_shows_the_link_instead()
    {
        var vm = new IntelDriverViewModel(new FakeIntelGpuInfo(IGpu), _intel, _ => false, "", _pipeline, new FakeDiskSpace(), _dialogs,
            _files, _w.State, _ => throw new InvalidOperationException("no browser"));
        vm.OpenDownloadPageCommand.Execute(null);
        vm.Log.ShouldContain(IntelDriverPages.Assistant.ToString());
    }

    [Fact]
    public void Switch_off_shows_the_exact_warning()
    {
        var vm = Vm();
        vm.InstallEnabled.ShouldBeFalse();
        vm.InstallWarning.ShouldBe(IntelDriverSwitch.OffMessage);
    }

    [Fact]
    public async Task Use_local_file_prepares_it_in_the_local_folder()
    {
        var vm = Vm();
        _pipeline.Prepared = Prepared();
        await vm.UseLocalFileCommand.ExecuteAsync(null);   // no file picked: nothing happens
        _pipeline.Calls.ShouldBeEmpty();
        _files.ExeResult = @"C:\Downloads\gfx.exe";
        await vm.UseLocalFileCommand.ExecuteAsync(null);
        _pipeline.Calls.ShouldBe([$@"prepare C:\Downloads\gfx.exe {Path.Combine(vm.WorkFolder, "local")}"]);
        vm.Prepared.ShouldNotBeNull();
        vm.ComparisonText.ShouldBe("Newer than yours");
        vm.ResultIsSuccess.ShouldBeTrue();
        vm.Log.ShouldContain("checking");   // pipeline progress reaches the log
    }

    [Fact]
    public async Task Wrong_gpu_message_is_shown()
    {
        var vm = Vm();
        _pipeline.PrepareThrows = new InvalidOperationException(IntelInf.WrongGpu);
        _files.ExeResult = @"C:\Downloads\gfx.exe";
        await vm.UseLocalFileCommand.ExecuteAsync(null);
        vm.ResultText.ShouldBe(IntelInf.WrongGpu);
        vm.ResultIsError.ShouldBeTrue();
        vm.Prepared.ShouldBeNull();
        vm.OpenIntelInstallerCommand.CanExecute(null).ShouldBeFalse();
    }

    [Fact]
    public async Task Open_installer_after_critical_confirm()
    {
        var vm = await PreparedVm();
        vm.OpenIntelInstallerCommand.CanExecute(null).ShouldBeTrue();
        await vm.OpenIntelInstallerCommand.ExecuteAsync(null);
        _dialogs.Critical.ShouldHaveSingleItem().ShouldHaveSingleItem().Tier.ShouldBe(Core.Catalog.Tier.Critical);
        _pipeline.Calls[^1].ShouldBe("open Default");
        vm.ResultIsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task Declined_critical_changes_nothing()
    {
        var vm = await PreparedVm();
        _dialogs.CriticalAnswer = false;
        await vm.OpenIntelInstallerCommand.ExecuteAsync(null);
        _pipeline.Calls.Count.ShouldBe(1);   // only the prepare
    }

    [Fact]
    public async Task Blocked_restore_point_asks_and_retries_with_the_choice()
    {
        var vm = await PreparedVm();
        _pipeline.Results.Enqueue(new IntelDriverResult(false, false, "blocked", new RestorePointResult(RestorePointOutcome.Disabled, null)));
        _dialogs.BlockedAnswers.Enqueue(RestorePointChoice.EnableSystemRestore);
        await vm.OpenIntelInstallerCommand.ExecuteAsync(null);
        _pipeline.Calls.Skip(1).ShouldBe(["open Default", "open EnableSystemRestore"]);
        vm.ResultIsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task Install_refuses_when_switched_off_even_if_executed_directly()
    {
        var vm = await PreparedVm();
        vm.InstallDriverOnlyCommand.CanExecute(null).ShouldBeFalse();
        await vm.InstallDriverOnlyCommand.ExecuteAsync(null);
        _pipeline.Calls.Count.ShouldBe(1);
        _dialogs.Critical.ShouldBeEmpty();
        vm.ResultText.ShouldBe(vm.InstallWarning);
    }

    [Fact]
    public async Task Switch_on_install_runs_after_critical_confirm()
    {
        var vm = await PreparedVm(installEnabled: true);
        vm.InstallWarning.ShouldBeNull();
        await vm.InstallDriverOnlyCommand.ExecuteAsync(null);
        _pipeline.Calls[^1].ShouldBe("install Default");
        _dialogs.Critical.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Working_folder_can_be_deleted_after_prepare_and_disables_the_installer()
    {
        var root = Path.Combine(Directory.CreateTempSubdirectory("apexrig-intelvm").FullName, IntelDriverViewModel.FolderName);
        var run = Path.Combine(root, "local");
        Directory.CreateDirectory(Path.Combine(run, "extracted"));
        var vm = Vm();
        vm.WorkFolder = root;
        _pipeline.Prepared = Prepared();
        _files.ExeResult = @"C:\Downloads\gfx.exe";
        await vm.UseLocalFileCommand.ExecuteAsync(null);
        vm.CanDeleteWorkFolder.ShouldBeTrue();

        await vm.DeleteWorkFolderCommand.ExecuteAsync(null);

        _files.Confirms.ShouldBe(1);
        Directory.Exists(run).ShouldBeFalse();
        vm.Prepared.ShouldBeNull();
        vm.OpenIntelInstallerCommand.CanExecute(null).ShouldBeFalse();
    }

    [Fact]
    public void Browse_always_uses_a_dedicated_subfolder()
    {
        var vm = Vm();
        _files.FolderResult = @"D:\Stuff";
        vm.BrowseFolderCommand.Execute(null);
        vm.WorkFolder.ShouldBe(Path.Combine(@"D:\Stuff", IntelDriverViewModel.FolderName));
    }
}
