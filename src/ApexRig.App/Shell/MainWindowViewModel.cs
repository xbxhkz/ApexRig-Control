using ApexRig.App.Services;
using ApexRig.Core.Platform;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ApexRig.App.Shell;

public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly SettingsStore _settings;

    public MainWindowViewModel(InteractiveUser? user, SettingsStore settings)
    {
        _settings = settings;
        TitleText = user is null
            ? "ApexRig-Control — Per-user tweaks unavailable (no signed-in user found)"
            : $"ApexRig-Control — Tweaking: {user.AccountName}";
        AdvancedMode = settings.Current.AdvancedMode;
        _settings.Changed += (_, s) => AdvancedMode = s.AdvancedMode;
    }

    public MainWindowViewModel(UserContext user, SettingsStore settings) : this(user.User, settings) { }

    public string TitleText { get; }

    /// <summary>Shows Advanced and Critical tweaks. Persisted.</summary>
    [ObservableProperty]
    public partial bool AdvancedMode { get; set; }

    /// <summary>Raised the first time Advanced mode is turned on, ever.</summary>
    public event EventHandler? AdvancedIntroRequested;

    partial void OnAdvancedModeChanged(bool value)
    {
        if (_settings is null) return; // during construction
        var showIntro = value && !_settings.Current.AdvancedIntroShown;
        _settings.Update(s => s with { AdvancedMode = value, AdvancedIntroShown = s.AdvancedIntroShown || value });
        if (showIntro) AdvancedIntroRequested?.Invoke(this, EventArgs.Empty);
    }
}
