using ApexRig.App.Apply;
using ApexRig.App.Presets;
using ApexRig.Core.Presets;
using ApexRig.Core.Storage;
using ApexRig.App.Services;
using ApexRig.App.Tweaks;
using ApexRig.Core.Engine;
using Microsoft.Extensions.DependencyInjection;

namespace ApexRig.App.Pages;

/// <summary>Pages are resolved by NavigationView through the service provider.</summary>
public static class PageRegistrations
{
    public static void Add(IServiceCollection s)
    {
        s.AddSingleton<DashboardViewModel>();
        s.AddSingleton<DashboardPage>();
        s.AddSingleton<TweaksViewModel>();
        s.AddSingleton<TweaksPage>();
        s.AddSingleton(sp => new HistoryViewModel(sp.GetRequiredService<CatalogState>(), sp.GetRequiredService<RevertService>(),
            set => sp.GetRequiredService<ApplyFlow>().RunAsync(set)));
        s.AddSingleton<HistoryPage>();
        s.AddSingleton<IFileDialogs, WpfFileDialogs>();
        s.AddSingleton(sp => new UserPresetStore(Path.Combine(sp.GetRequiredService<DataPaths>().Root, "presets")));
        s.AddSingleton(sp => new PresetsViewModel(sp.GetRequiredService<CatalogState>(), sp.GetRequiredService<ApplyFlow>(),
            sp.GetRequiredService<UserPresetStore>(), sp.GetRequiredService<SettingsStore>(), sp.GetRequiredService<IFileDialogs>(),
            PresetLoader.LoadEmbedded(), sp.GetRequiredService<IActionHandler>()));
        s.AddSingleton<PresetsPage>();
        s.AddSingleton<ImpactPage>();
        s.AddSingleton<SettingsViewModel>();
        s.AddSingleton<SettingsPage>();
    }
}
