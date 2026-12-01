using ApexRig.App.Motion;
using ApexRig.App.Services;
using ApexRig.Core.Storage;

namespace ApexRig.App.Tests.Motion;

public sealed class MotionPolicyTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("apexrig-motion").FullName;
    private bool _windows = true;
    public void Dispose() => Directory.Delete(_dir, true);

    private (MotionPolicy policy, SettingsStore settings) Make(AnimationMode mode)
    {
        var settings = new SettingsStore(Path.Combine(_dir, "settings.json"));
        settings.Update(s => s with { Animations = mode });
        return (new MotionPolicy(settings, () => _windows), settings);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FollowWindows_uses_windows_setting(bool windows)
    {
        _windows = windows;
        Make(AnimationMode.FollowWindows).policy.Enabled.ShouldBe(windows);
    }

    [Fact]
    public void On_ignores_windows_off()
    {
        _windows = false;
        Make(AnimationMode.On).policy.Enabled.ShouldBeTrue();
    }

    [Fact]
    public void Off_ignores_windows_on()
    {
        _windows = true;
        Make(AnimationMode.Off).policy.Enabled.ShouldBeFalse();
    }

    [Fact]
    public void Changed_raised_when_setting_changes()
    {
        var (policy, settings) = Make(AnimationMode.On);
        var raised = 0;
        policy.Changed += (_, _) => raised++;
        settings.Update(s => s with { Animations = AnimationMode.Off });
        raised.ShouldBe(1);
        policy.Enabled.ShouldBeFalse();
    }

    [Fact]
    public void Refresh_rereads_windows_setting_and_raises_changed()
    {
        var (policy, _) = Make(AnimationMode.FollowWindows);
        var raised = 0;
        policy.Changed += (_, _) => raised++;
        _windows = false;
        policy.Refresh();
        policy.Enabled.ShouldBeFalse();
        raised.ShouldBe(1);
    }
}
