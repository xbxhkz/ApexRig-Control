using ApexRig.App.Apply;
using ApexRig.App.Impact;
using ApexRig.App.Power;
using ApexRig.App.Interrupts;
using ApexRig.Core.Dynamic;
using ApexRig.Core.Platform;
using ApexRig.App.Presets;
using ApexRig.Core.Impact;
using ApexRig.Windows.Metrics;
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
        s.AddSingleton<IDpcIsrSampler, KernelDpcIsrSampler>();
        s.AddSingleton<BootDurationReader>();
        s.AddSingleton<IMetricCollector, SystemMetricCollector>();
        s.AddSingleton<SnapshotEngine>();
        s.AddSingleton(sp => new SnapshotStore(Path.Combine(sp.GetRequiredService<DataPaths>().Root, "snapshots.json")));
        s.AddSingleton(sp => new ImpactViewModel(sp.GetRequiredService<CatalogState>(), sp.GetRequiredService<SnapshotEngine>(),
            sp.GetRequiredService<SnapshotStore>(), () => DateTimeOffset.Now - TimeSpan.FromMilliseconds(Environment.TickCount64)));
        s.AddSingleton<ImpactPage>();
        s.AddSingleton(sp => new PowerViewModel(sp.GetRequiredService<CatalogState>(), sp.GetRequiredService<IPowerAccess>(),
            sp.GetRequiredService<PowerTweakSource>(), sp.GetRequiredService<ChangeSet>(), sp.GetRequiredService<IFileDialogs>(),
            sp.GetRequiredService<ILiveConditions>()));
        s.AddSingleton<PowerPage>();
        s.AddSingleton(sp => new InterruptsViewModel(sp.GetRequiredService<CatalogState>(), sp.GetRequiredService<IDeviceInventory>(),
            sp.GetRequiredService<IRegistryAccess>(), sp.GetRequiredService<MsiTweakSource>(), sp.GetRequiredService<ChangeSet>(),
            sp.GetRequiredService<SettingsStore>(), sp.GetRequiredService<MsiTweakSource>().Reference));
        s.AddSingleton<InterruptsPage>();
        s.AddSingleton<SettingsViewModel>();
        s.AddSingleton<SettingsPage>();
    }
}
