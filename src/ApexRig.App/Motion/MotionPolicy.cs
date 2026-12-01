using ApexRig.App.Services;
using ApexRig.Core.Storage;

namespace ApexRig.App.Motion;

/// <summary>
/// The single answer to "should this animate?". Follow Windows (default) honours the system
/// "Animation effects" setting; On/Off override it. When false, every animation jumps to its end state.
/// </summary>
public sealed class MotionPolicy
{
    private readonly SettingsStore _settings;
    private readonly Func<bool> _windowsAnimationsEnabled;
    private bool _windows;

    public MotionPolicy(SettingsStore settings, Func<bool> windowsAnimationsEnabled)
    {
        _settings = settings;
        _windowsAnimationsEnabled = windowsAnimationsEnabled;
        _windows = windowsAnimationsEnabled();
        settings.Changed += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool Enabled => _settings.Current.Animations switch
    {
        AnimationMode.On => true,
        AnimationMode.Off => false,
        _ => _windows,
    };

    public event EventHandler? Changed;

    /// <summary>Re-reads the Windows setting; call when Windows reports a preference change.</summary>
    public void Refresh()
    {
        _windows = _windowsAnimationsEnabled();
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
