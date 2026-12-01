using ApexRig.App.Services;
using ApexRig.App.Shell;
using ApexRig.Core.Platform;
using ApexRig.Core.Storage;

namespace ApexRig.App.Tests.Shell;

public sealed class MainWindowViewModelTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("apexrig-app").FullName;
    private string SettingsPath => Path.Combine(_dir, "settings.json");
    public void Dispose() => Directory.Delete(_dir, true);

    private MainWindowViewModel Vm(InteractiveUser? user = null) =>
        new(user, new SettingsStore(SettingsPath));

    [Fact]
    public void Title_shows_account_name() =>
        Vm(new InteractiveUser("S-1", @"PC\alex", 1)).TitleText.ShouldBe(@"ApexRig-Control — Tweaking: PC\alex");

    [Fact]
    public void Title_when_no_user_explains_unavailable() =>
        Vm().TitleText.ShouldBe("ApexRig-Control — Per-user tweaks unavailable (no signed-in user found)");

    [Fact]
    public void Turning_advanced_on_first_time_raises_intro_once()
    {
        var vm = Vm();
        var raised = 0;
        vm.AdvancedIntroRequested += (_, _) => raised++;
        vm.AdvancedMode = true;
        vm.AdvancedMode = false;
        vm.AdvancedMode = true;
        raised.ShouldBe(1);

        var reopened = Vm();
        reopened.AdvancedIntroRequested += (_, _) => raised++;
        reopened.AdvancedMode = false;
        reopened.AdvancedMode = true;
        raised.ShouldBe(1);
    }

    [Fact]
    public void AdvancedMode_persists_to_settings_file()
    {
        Vm().AdvancedMode = true;
        AppSettings.Load(SettingsPath).AdvancedMode.ShouldBeTrue();
        Vm().AdvancedMode.ShouldBeTrue();
    }

    [Fact]
    public void SettingsStore_raises_changed_on_update()
    {
        var s = new SettingsStore(SettingsPath);
        AppSettings? seen = null;
        s.Changed += (_, a) => seen = a;
        s.Update(a => a with { Animations = AnimationMode.Off });
        seen!.Animations.ShouldBe(AnimationMode.Off);
    }
}
