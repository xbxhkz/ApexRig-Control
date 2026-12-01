using ApexRig.App.Services;
using ApexRig.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ApexRig.App.Pages;

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly SettingsStore _settings;

    public SettingsViewModel(SettingsStore settings, DataPaths paths)
    {
        _settings = settings;
        Theme = settings.Current.Theme;
        DataLocation = paths.Root;
        DataMode = paths.IsPortable ? "Portable (data stored beside the app)" : "Installed (data stored in ProgramData, admin-only)";
    }

    public IReadOnlyList<string> Themes { get; } = ["system", "dark", "light"];
    public string DataLocation { get; }
    public string DataMode { get; }

    [ObservableProperty] public partial string Theme { get; set; }

    partial void OnThemeChanged(string value)
    {
        if (_settings is null) return;
        _settings.Update(s => s with { Theme = value });
    }
}
