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
        s.AddSingleton(sp => new TweaksViewModel(sp.GetRequiredService<CatalogState>(), sp.GetRequiredService<ChangeSet>(),
            sp.GetRequiredService<SettingsStore>(), sp.GetRequiredService<CheckState>()));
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
        s.AddSingleton(sp => new ApexRig.App.Nvidia.NvidiaViewModel(sp.GetRequiredService<CatalogState>(), sp.GetRequiredService<INvidiaDrs>(),
            sp.GetRequiredService<NvidiaTweakSource>(), sp.GetRequiredService<ChangeSet>(), sp.GetRequiredService<SettingsStore>(),
            ApexRig.Core.Nvidia.NvidiaCurated.LoadEmbedded(), ApexRig.Core.Nvidia.NvidiaSettingNames.LoadEmbedded(),
            sp.GetRequiredService<IFileDialogs>()));
        s.AddSingleton(sp => new ApexRig.App.Nvidia.DriverViewModel(sp.GetRequiredService<CatalogState>(),
            sp.GetRequiredService<ApexRig.Core.NvidiaDriver.IGpuInfo>(), sp.GetRequiredService<ApexRig.Core.NvidiaDriver.IDriverCatalog>(),
            sp.GetRequiredService<ApexRig.Core.NvidiaDriver.IDriverBuildPipeline>(), sp.GetRequiredService<IDeviceInventory>(),
            sp.GetRequiredService<ILiveConditions>(), sp.GetRequiredService<ApexRig.Core.NvidiaDriver.IDiskSpace>(),
            sp.GetRequiredService<SettingsStore>(), sp.GetRequiredService<IDialogService>(), sp.GetRequiredService<IFileDialogs>(),
            sp.GetRequiredService<ApexRig.App.Nvidia.DeepCleanSupport>(),
            () => new ApexRig.Windows.NvidiaDriver.DriverInstaller().InstalledPackages()));
        s.AddSingleton<NvidiaPage>();
        s.AddSingleton(sp => new ApexRig.App.Amd.AmdViewModel(sp.GetRequiredService<CatalogState>(), sp.GetRequiredService<IAmdSettings>(),
            sp.GetRequiredService<IAmdProfiles>(), sp.GetRequiredService<IAmdAdapter>(),
            sp.GetRequiredService<ApexRig.Core.AmdDriver.IAmdCardInfo>(), sp.GetRequiredService<AmdTweakSource>(),
            sp.GetRequiredService<ChangeSet>(), sp.GetRequiredService<SettingsStore>(), ApexRig.Core.Amd.AmdCatalog.LoadCurated(),
            ApexRig.Core.Amd.AmdCatalog.LoadProfileProperties(), ApexRig.Core.Amd.AmdCatalog.LoadUmdNames(),
            sp.GetRequiredService<IDialogService>(), sp.GetRequiredService<IFileDialogs>()));
        s.AddSingleton(sp => new ApexRig.App.Amd.AmdDriverViewModel(sp.GetRequiredService<ApexRig.Core.AmdDriver.IAmdCardInfo>(),
            sp.GetRequiredService<IAmdSettings>(), sp.GetRequiredService<ApexRig.Core.AmdDriver.IAmdDriverLookup>(),
            sp.GetRequiredService<ApexRig.Core.AmdDriver.IAmdDriverPipeline>(), sp.GetRequiredService<ApexRig.Core.NvidiaDriver.IDiskSpace>(),
            sp.GetRequiredService<IDialogService>(), sp.GetRequiredService<IFileDialogs>(), sp.GetRequiredService<CatalogState>(),
            deepClean: ApexRig.Core.AmdDriver.AmdDriverSwitch.DeepCleanEnabled
                ? new ApexRig.Core.NvidiaDriver.DeepClean.DeepCleanLaunch(
                    sp.GetRequiredService<ApexRig.Core.NvidiaDriver.DeepClean.DeepCleanPreflight>(),
                    Environment.ProcessPath ?? "", sp.GetRequiredService<ApexRig.Core.Storage.DataPaths>().IsPortable)
                : null));
        s.AddSingleton<AmdPage>();
        s.AddSingleton(sp => new ApexRig.App.Intel.IntelViewModel(sp.GetRequiredService<CatalogState>(), sp.GetRequiredService<IIntelSettings>(),
            sp.GetRequiredService<IIntelAdapter>(), sp.GetRequiredService<IntelTweakSource>(), sp.GetRequiredService<ChangeSet>(),
            sp.GetRequiredService<SettingsStore>(), ApexRig.Core.Intel.IntelCatalog.LoadCurated(), ApexRig.Core.Intel.IntelCatalog.LoadRawNames(),
            ApexRig.Core.Intel.IntelCatalog.LoadArcDevices(), sp.GetRequiredService<ApexRig.App.Intel.IntelDisplayIds>(),
            sp.GetRequiredService<IFileDialogs>()));
        s.AddSingleton(sp => new ApexRig.App.Intel.IntelDriverViewModel(sp.GetRequiredService<ApexRig.Core.IntelDriver.IIntelGpuInfo>(),
            sp.GetRequiredService<IIntelSettings>(), ApexRig.Core.Intel.IntelCatalog.LoadArcDevices().IsArc,
            sp.GetRequiredService<ICpuInfo>().Facts.Name, sp.GetRequiredService<ApexRig.Core.IntelDriver.IIntelDriverPipeline>(),
            sp.GetRequiredService<ApexRig.Core.NvidiaDriver.IDiskSpace>(), sp.GetRequiredService<IDialogService>(),
            sp.GetRequiredService<IFileDialogs>(), sp.GetRequiredService<CatalogState>(), ApexRig.App.Services.BrowserLauncher.Open));
        s.AddSingleton<IntelPage>();
        s.AddSingleton<SettingsViewModel>();
        s.AddSingleton<SettingsPage>();
    }
}
