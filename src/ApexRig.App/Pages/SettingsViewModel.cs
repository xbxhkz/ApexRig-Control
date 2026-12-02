using ApexRig.App.Services;
using ApexRig.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ApexRig.App.Pages;

public sealed record AnimationOption(AnimationMode Mode, string Label);

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly SettingsStore _settings;

    public SettingsViewModel(SettingsStore settings, DataPaths paths, UpdateService updates)
    {
        Updates = updates;
        _settings = settings;
        Animation = AnimationModes.Single(o => o.Mode == settings.Current.Animations);
        DataLocation = paths.Root;
        DataMode = paths.IsPortable ? "Portable (data stored beside the app)" : "Installed (data stored in ProgramData, admin-only)";
    }

    public string VersionText { get; } = AppInfo.DisplayText;
    public UpdateService Updates { get; }

    public IReadOnlyList<AnimationOption> AnimationModes { get; } =
    [
        new(AnimationMode.FollowWindows, "Follow Windows"),
        new(AnimationMode.On, "On"),
        new(AnimationMode.Off, "Off"),
    ];

    public string DataLocation { get; }
    public string DataMode { get; }

    [ObservableProperty] public partial AnimationOption Animation { get; set; }

    partial void OnAnimationChanged(AnimationOption value)
    {
        if (_settings is null) return; // during construction
        _settings.Update(s => s with { Animations = value.Mode });
    }
}
