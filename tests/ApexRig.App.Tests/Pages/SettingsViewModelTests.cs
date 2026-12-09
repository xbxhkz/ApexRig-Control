using ApexRig.App.Pages;
using ApexRig.App.Services;
using ApexRig.Core.Storage;
using ApexRig.Core.Updates;

namespace ApexRig.App.Tests.Pages;

public sealed class SettingsViewModelTests : IDisposable
{
    private sealed class NoChecker : IUpdateChecker
    {
        public Task<UpdateResult> CheckAsync(ReleaseVersion current, CancellationToken ct) => Task.FromResult<UpdateResult>(new UpdateResult.UpToDate());
    }

    private readonly TestWorld _w = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("apexrig-settings-").FullName;

    public void Dispose()
    {
        _w.Dispose();
        Directory.Delete(_dir, true);
    }

    private SettingsViewModel Vm() => new(_w.Settings, new DataPaths(_dir, true),
        new UpdateService(_w.Settings, new NoChecker(), false, new ReleaseVersion(0, 11, 0, null), _ => { }));

    [Fact]
    public void Settings_switch_persists()
    {
        var vm = Vm();
        vm.ShowIntelPage.ShouldBeFalse();
        AppSettings? raised = null;
        _w.Settings.Changed += (_, s) => raised = s;
        vm.ShowIntelPage = true;
        _w.Settings.Current.ShowIntelPage.ShouldBeTrue();
        raised.ShouldNotBeNull().ShowIntelPage.ShouldBeTrue();
        Vm().ShowIntelPage.ShouldBeTrue();
        SettingsViewModel.ShowIntelPageLabel.ShouldBe("Show the Intel graphics page");
        SettingsViewModel.ShowIntelPageHelp.ShouldBe("Shown automatically for Arc cards and PCs whose only graphics is Intel.");
    }
}
