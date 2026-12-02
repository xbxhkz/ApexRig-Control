using ApexRig.App.Services;
using ApexRig.Core.Storage;
using ApexRig.Core.Updates;

namespace ApexRig.App.Tests.Services;

public sealed class UpdateServiceTests : IDisposable
{
    private sealed class CountingChecker(UpdateResult result) : IUpdateChecker
    {
        public int Calls { get; private set; }
        public Task<UpdateResult> CheckAsync(ReleaseVersion current, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(result);
        }
    }

    private static readonly ReleaseVersion Current = new(0, 4, 0, null);
    private static readonly Uri Page = new("https://github.com/xbxhkz/ApexRig-Control/releases/tag/v0.5.0");

    private readonly TestWorld _w = new();
    private readonly List<Uri> _opened = [];

    private UpdateService Service(bool enabled, UpdateResult? result = null, CountingChecker? checker = null) =>
        new(_w.Settings, checker ?? new CountingChecker(result ?? new UpdateResult.UpToDate()), enabled, Current, _opened.Add);

    private void Choice(UpdateCheckChoice c) => _w.Settings.Update(s => s with { UpdateCheck = c });

    [Fact]
    public async Task Gated_off_never_checks_or_prompts()
    {
        foreach (var c in Enum.GetValues<UpdateCheckChoice>())
        {
            Choice(c);
            var checker = new CountingChecker(new UpdateResult.Newer(new(9, 9, 9, null), Page));
            var s = Service(enabled: false, checker: checker);
            s.ShowPrompt.ShouldBeFalse();
            s.ShowSettingsToggle.ShouldBeFalse();
            await s.CheckOnStartupAsync(TestContext.Current.CancellationToken);
            checker.Calls.ShouldBe(0);
            s.NewVersionText.ShouldBeNull();
        }
    }

    [Fact]
    public void Prompt_shows_once_when_unasked()
    {
        var s = Service(enabled: true);
        s.ShowPrompt.ShouldBeTrue();
        s.ShowSettingsToggle.ShouldBeTrue();
        s.DeclineCommand.Execute(null);
        _w.Settings.Current.UpdateCheck.ShouldBe(UpdateCheckChoice.Off);
        s.ShowPrompt.ShouldBeFalse();
        Service(enabled: true).ShowPrompt.ShouldBeFalse();

        Choice(UpdateCheckChoice.Unasked);
        var t = Service(enabled: true);
        t.TurnOnCommand.Execute(null);
        _w.Settings.Current.UpdateCheck.ShouldBe(UpdateCheckChoice.On);
        t.ShowPrompt.ShouldBeFalse();
        t.IsOn.ShouldBeTrue();
    }

    [Fact]
    public async Task Startup_check_runs_only_when_on()
    {
        var off = new CountingChecker(new UpdateResult.UpToDate());
        Choice(UpdateCheckChoice.Off);
        await Service(true, checker: off).CheckOnStartupAsync(TestContext.Current.CancellationToken);
        off.Calls.ShouldBe(0);

        var unasked = new CountingChecker(new UpdateResult.UpToDate());
        Choice(UpdateCheckChoice.Unasked);
        await Service(true, checker: unasked).CheckOnStartupAsync(TestContext.Current.CancellationToken);
        unasked.Calls.ShouldBe(0);

        var on = new CountingChecker(new UpdateResult.UpToDate());
        Choice(UpdateCheckChoice.On);
        await Service(true, checker: on).CheckOnStartupAsync(TestContext.Current.CancellationToken);
        on.Calls.ShouldBe(1);
    }

    [Fact]
    public async Task Newer_version_offers_release_page()
    {
        Choice(UpdateCheckChoice.On);
        var s = Service(true, new UpdateResult.Newer(new(0, 5, 0, null), Page));
        await s.CheckOnStartupAsync(TestContext.Current.CancellationToken);
        s.NewVersionText.ShouldBe("ApexRig-Control 0.5.0 is available.");
        s.ViewReleaseCommand.Execute(null);
        _opened.ShouldBe([Page]);
        s.DismissCommand.Execute(null);
        s.NewVersionText.ShouldBeNull();
    }

    [Fact]
    public async Task Failed_check_is_silent()
    {
        Choice(UpdateCheckChoice.On);
        var s = Service(true, new UpdateResult.Failed("offline"));
        await s.CheckOnStartupAsync(TestContext.Current.CancellationToken);
        s.NewVersionText.ShouldBeNull();
        s.ViewReleaseCommand.Execute(null);
        _opened.ShouldBeEmpty();
    }

    [Fact]
    public void Settings_toggle_sets_choice()
    {
        var s = Service(true);
        s.IsOn = true;
        _w.Settings.Current.UpdateCheck.ShouldBe(UpdateCheckChoice.On);
        s.IsOn = false;
        _w.Settings.Current.UpdateCheck.ShouldBe(UpdateCheckChoice.Off);
        s.ShowPrompt.ShouldBeFalse();
    }

    public void Dispose() => _w.Dispose();
}
