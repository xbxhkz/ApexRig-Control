using ApexRig.Core.Storage;
using ApexRig.Core.Updates;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ApexRig.App.Services;

/// <summary>
/// The opt-in update check, shared by the Dashboard (one-time question, "new version" bar) and Settings (toggle).
/// When <c>enabled</c> is false (this build, while the repo is private) nothing is shown and no request is ever made.
/// </summary>
public sealed partial class UpdateService : ObservableObject
{
    private readonly SettingsStore _settings;
    private readonly IUpdateChecker _checker;
    private readonly bool _enabled;
    private readonly ReleaseVersion _current;
    private readonly Action<Uri> _openBrowser;
    private Uri? _page;

    public UpdateService(SettingsStore settings, IUpdateChecker checker, bool enabled, ReleaseVersion current, Action<Uri> openBrowser)
    {
        _settings = settings;
        _checker = checker;
        _enabled = enabled;
        _current = current;
        _openBrowser = openBrowser;
        settings.Changed += (_, _) =>
        {
            OnPropertyChanged(nameof(ShowPrompt));
            OnPropertyChanged(nameof(IsOn));
        };
    }

    private UpdateCheckChoice Choice => _settings.Current.UpdateCheck;

    public bool ShowPrompt => _enabled && Choice == UpdateCheckChoice.Unasked;
    public bool ShowSettingsToggle => _enabled;

    public bool IsOn
    {
        get => Choice == UpdateCheckChoice.On;
        set => Set(value ? UpdateCheckChoice.On : UpdateCheckChoice.Off);
    }

    [ObservableProperty] public partial string? NewVersionText { get; private set; }

    [RelayCommand]
    private void TurnOn() => Set(UpdateCheckChoice.On);

    [RelayCommand]
    private void Decline() => Set(UpdateCheckChoice.Off);

    [RelayCommand]
    private void ViewRelease()
    {
        if (_page is not null) _openBrowser(_page);   // only ever a host-checked github.com release page
    }

    [RelayCommand]
    private void Dismiss()
    {
        NewVersionText = null;
        _page = null;
    }

    /// <summary>Runs once per start, only when the build shows the feature and the user turned it on. Failures are silent.</summary>
    public async Task CheckOnStartupAsync(CancellationToken ct)
    {
        if (!_enabled || Choice != UpdateCheckChoice.On) return;
        if (await _checker.CheckAsync(_current, ct) is UpdateResult.Newer newer)
        {
            _page = newer.Page;
            NewVersionText = $"ApexRig-Control {newer.Version} is available.";
        }
    }

    private void Set(UpdateCheckChoice c)
    {
        if (!_enabled) return;
        _settings.Update(s => s with { UpdateCheck = c });
    }
}
