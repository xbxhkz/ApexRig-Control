using ApexRig.App.Apply;
using ApexRig.App.Motion;
using ApexRig.App.Pages;
using ApexRig.App.Services;
using ApexRig.App.Shell;
using ApexRig.App.Tweaks;
using ApexRig.Core.Catalog;
using ApexRig.Core.Engine;
using ApexRig.Core.Journal;
using ApexRig.Core.NvidiaDriver.DeepClean;
using ApexRig.Core.Platform;
using ApexRig.Core.Storage;
using ApexRig.Windows;
using ApexRig.Windows.NvidiaDriver.DeepClean;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ApexRig.App;

public static class Hosting
{
    /// <summary>Wires Core + Windows services. The catalog is loaded and validated by the caller first.</summary>
    public static IHost Build(string exeDir, TweakCatalog catalog)
    {
        var paths = DataPaths.Resolve(exeDir, Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
        if (paths.IsPortable) Directory.CreateDirectory(paths.Root);
        else SecureDirectory.EnsureAdminOnly(paths.Root);

        var user = new UserContext(new InteractiveUserResolver().Resolve());
        var appExe = Environment.ProcessPath ?? Path.Combine(exeDir, "ApexRig-Control.exe");

        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        var s = builder.Services;

        s.AddSingleton(paths);
        s.AddSingleton(user);
        s.AddSingleton(catalog);
        s.AddSingleton(TimeProvider.System);
        var settings = new SettingsStore(paths.SettingsFile);
        s.AddSingleton(settings);
        s.AddSingleton(new MotionPolicy(settings, () => System.Windows.SystemParameters.ClientAreaAnimation));

        s.AddSingleton<IRegistryAccess>(_ => new RegistryAccess(user.User));
        s.AddSingleton<IServiceAccess, ServiceAccess>();
        s.AddSingleton<IScheduledTaskAccess, ScheduledTaskAccess>();
        s.AddSingleton<IPowerAccess, PowerAccess>();
        // Requests persist in the data folder so History can still undo them after a restart (review C1).
        s.AddSingleton(sp => new ApexRig.Core.Dynamic.PowerTweakSource(sp.GetRequiredService<IPowerAccess>(),
            ApexRig.Core.Dynamic.PowerSettingsReference.For(ApexRig.Core.Dynamic.PowerSettingsReference.LoadEmbedded(),
                sp.GetRequiredService<LiveConditions>()),
            new ApexRig.Core.Dynamic.DynamicRequestFile(Path.Combine(sp.GetRequiredService<DataPaths>().Root, "power-requests.json"))));
        s.AddSingleton<ApexRig.Core.Dynamic.IDynamicTweakSource>(sp => sp.GetRequiredService<ApexRig.Core.Dynamic.PowerTweakSource>());
        s.AddSingleton<IDeviceInventory, DeviceInventory>();
        // Opt-in update check: hidden and never called while ReleaseInfo.UpdateCheckEnabled is false (private repo).
        s.AddSingleton<ApexRig.Core.Updates.IUpdateChecker>(_ => new ApexRig.Core.Updates.GitHubUpdateChecker(new System.Net.Http.HttpClientHandler()));
        s.AddSingleton(sp => new UpdateService(sp.GetRequiredService<SettingsStore>(), sp.GetRequiredService<ApexRig.Core.Updates.IUpdateChecker>(),
            ApexRig.Core.Updates.ReleaseInfo.UpdateCheckEnabled,
            ApexRig.Core.Updates.ReleaseVersion.TryParse(AppInfo.Version, out var v) ? v! : new ApexRig.Core.Updates.ReleaseVersion(0, 0, 0, null),
            BrowserLauncher.Open));
        s.AddSingleton(sp => new ApexRig.Core.Dynamic.MsiTweakSource(sp.GetRequiredService<IDeviceInventory>(),
            ApexRig.Core.Dynamic.MsiReference.LoadEmbedded(),
            new ApexRig.Core.Dynamic.DynamicRequestFile(Path.Combine(sp.GetRequiredService<DataPaths>().Root, "msi-requests.json"))));
        s.AddSingleton<ApexRig.Core.Dynamic.IDynamicTweakSource>(sp => sp.GetRequiredService<ApexRig.Core.Dynamic.MsiTweakSource>());
        // NVIDIA driver profile settings (hidden when there's no NVIDIA GPU/driver).
        s.AddSingleton<ApexRig.Windows.Nvidia.NvidiaDrs>();
        s.AddSingleton<INvidiaDrs>(sp => sp.GetRequiredService<ApexRig.Windows.Nvidia.NvidiaDrs>());
        s.AddSingleton<ApexRig.Core.NvidiaDriver.INvidiaDefaults>(sp => sp.GetRequiredService<ApexRig.Windows.Nvidia.NvidiaDrs>());
        s.AddSingleton(sp => new ApexRig.Core.Dynamic.NvidiaTweakSource(sp.GetRequiredService<INvidiaDrs>(),
            ApexRig.Core.Nvidia.NvidiaCurated.LoadEmbedded(), ApexRig.Core.Nvidia.NvidiaSettingNames.LoadEmbedded(),
            new ApexRig.Core.Dynamic.DynamicRequestFile(Path.Combine(sp.GetRequiredService<DataPaths>().Root, "nvidia-requests.json"))));
        s.AddSingleton<ApexRig.Core.Dynamic.IDynamicTweakSource>(sp => sp.GetRequiredService<ApexRig.Core.Dynamic.NvidiaTweakSource>());
        // AMD driver settings (hidden when there's no AMD GPU). DEBUG: APEXRIG_FAKE_AMD=1 shows sample data.
        var fakeAmd = DebugFakeAmd.Create();
        s.AddSingleton<IAmdSettings>(_ => fakeAmd?.Settings ?? (IAmdSettings)ApexRig.Windows.Amd.AdlxSettings.Create());
        s.AddSingleton<IAmdProfiles>(sp => fakeAmd?.Profiles
            ?? ApexRig.Windows.Amd.AdlProfiles.Create(Path.Combine(sp.GetRequiredService<DataPaths>().Root, "amd-profiles.json")));
        s.AddSingleton<IAmdAdapter>(sp => fakeAmd?.Adapter ?? (IAmdAdapter)ApexRig.Windows.Amd.AmdAdapter.Create(
            sp.GetRequiredService<IAmdSettings>() is { IsAvailable: true } adlx ? adlx.GpuName : null));
        s.AddSingleton<ApexRig.Core.AmdDriver.IAmdCardInfo>(_ => fakeAmd?.Cards ?? (ApexRig.Core.AmdDriver.IAmdCardInfo)new ApexRig.Windows.AmdDriver.AmdCardInfo());
        s.AddSingleton(sp => new ApexRig.Core.Dynamic.AmdTweakSource(sp.GetRequiredService<IAmdSettings>(), sp.GetRequiredService<IAmdProfiles>(),
            sp.GetRequiredService<IAmdAdapter>(), ApexRig.Core.Amd.AmdCatalog.LoadCurated(), ApexRig.Core.Amd.AmdCatalog.LoadProfileProperties(),
            ApexRig.Core.Amd.AmdCatalog.LoadUmdNames(),
            new ApexRig.Core.Dynamic.DynamicRequestFile(Path.Combine(sp.GetRequiredService<DataPaths>().Root, "amd-requests.json"))));
        s.AddSingleton<ApexRig.Core.Dynamic.IDynamicTweakSource>(sp => sp.GetRequiredService<ApexRig.Core.Dynamic.AmdTweakSource>());
        // Intel driver settings (page shown for Arc, Intel-only PCs, or by the Settings switch). DEBUG: APEXRIG_FAKE_INTEL=1.
        var fakeIntel = DebugFakeIntel.Create();
        s.AddSingleton<IIntelSettings>(_ => fakeIntel?.Settings ?? ApexRig.Windows.Intel.IgclSettings.Create());
        s.AddSingleton<IIntelAdapter>(sp => fakeIntel?.Adapter ?? ApexRig.Windows.Intel.IntelAdapter.Create(
            ApexRig.Core.Intel.IntelCatalog.LoadArcDevices().IsArc,
            sp.GetRequiredService<IIntelSettings>() is not { IsAvailable: true } igcl || igcl.IsDiscrete));
        s.AddSingleton(_ => new ApexRig.App.Intel.IntelDisplayIds(fakeIntel is null ? ApexRig.Windows.Intel.IntelAdapter.DisplayPnpIds() : []));
        s.AddSingleton(sp => new ApexRig.Core.Dynamic.IntelTweakSource(sp.GetRequiredService<IIntelSettings>(), sp.GetRequiredService<IIntelAdapter>(),
            ApexRig.Core.Intel.IntelCatalog.LoadCurated(), ApexRig.Core.Intel.IntelCatalog.LoadRawNames(),
            new ApexRig.Core.Dynamic.DynamicRequestFile(Path.Combine(sp.GetRequiredService<DataPaths>().Root, "intel-requests.json"))));
        s.AddSingleton<ApexRig.Core.Dynamic.IDynamicTweakSource>(sp => sp.GetRequiredService<ApexRig.Core.Dynamic.IntelTweakSource>());
        // Intel Driver tab: checks a downloaded package always; installing it with pnputil only when the build switch is on.
        s.AddSingleton<ApexRig.Core.IntelDriver.IIntelGpuInfo>(_ => fakeIntel?.Gpus ?? new ApexRig.Windows.IntelDriver.IntelGpuInfo());
        s.AddSingleton<ApexRig.Core.IntelDriver.IIntelDriverPipeline>(sp => new ApexRig.Core.IntelDriver.IntelDriverPipeline(
            new ApexRig.Windows.IntelDriver.IntelSignature(), new ApexRig.Windows.NvidiaDriver.SevenZip(), new ApexRig.Windows.AmdDriver.PnpUtil(),
            sp.GetRequiredService<ApexRig.Core.NvidiaDriver.IDiskSpace>(), sp.GetRequiredService<IRestorePoints>(), sp.GetRequiredService<IJournal>(),
            SecureDirectory.EnsureAdminOnly, ApexRig.Windows.IntelDriver.IntelInstallerLauncher.StartAsync));
        // NVIDIA driver builder (Driver tab): lookup, download, verify, extract, slim and install.
        s.AddSingleton<ApexRig.Core.NvidiaDriver.IGpuInfo, ApexRig.Windows.NvidiaDriver.GpuInfo>();
        s.AddSingleton<ApexRig.Core.NvidiaDriver.IDriverCatalog>(_ => new ApexRig.Core.NvidiaDriver.DriverCatalogClient(new System.Net.Http.HttpClientHandler()));
        s.AddSingleton<ApexRig.Core.NvidiaDriver.IDiskSpace, ApexRig.Windows.NvidiaDriver.DiskSpace>();
        s.AddSingleton<ApexRig.Core.NvidiaDriver.IDriverBuildPipeline>(sp => new ApexRig.Core.NvidiaDriver.DriverBuildPipeline(
            new ApexRig.Windows.NvidiaDriver.DriverDownloader(new System.Net.Http.HttpClientHandler()),
            new ApexRig.Windows.NvidiaDriver.NvidiaSignature(), new ApexRig.Windows.NvidiaDriver.SevenZip(),
            new ApexRig.Windows.NvidiaDriver.DriverInstaller(), sp.GetRequiredService<ApexRig.Core.NvidiaDriver.IDiskSpace>(),
            sp.GetRequiredService<IRestorePoints>(), sp.GetRequiredService<IJournal>(),
            new ApexRig.Windows.NvidiaDriver.ShaderCaches(new InteractiveUserResolver()),
            sp.GetRequiredService<ApexRig.Core.NvidiaDriver.INvidiaDefaults>(), sp.GetRequiredService<INvidiaDrs>(),
            SecureDirectory.EnsureAdminOnly,
            deepClean: DeepCleanPreflight.EnabledInBuild
                ? new DeepCleanLaunch(sp.GetRequiredService<DeepCleanPreflight>(), appExe, paths.IsPortable)
                : null));
        // AMD Driver tab: lookup and checks always; installing (pnputil) and AMD deep clean only when the build switch is on.
        s.AddSingleton<ApexRig.Core.AmdDriver.IAmdDriverLookup>(_ => new ApexRig.Windows.AmdDriver.AmdDriverLookup(new System.Net.Http.HttpClientHandler()));
        s.AddSingleton<ApexRig.Core.AmdDriver.IAmdDriverPipeline>(sp => new ApexRig.Core.AmdDriver.AmdDriverPipeline(
            new ApexRig.Windows.AmdDriver.AmdDownloader(new System.Net.Http.HttpClientHandler()), new ApexRig.Windows.AmdDriver.AmdSignature(),
            new ApexRig.Windows.NvidiaDriver.SevenZip(), new ApexRig.Windows.AmdDriver.PnpUtil(), new ApexRig.Windows.AmdDriver.AmdDriverStore(),
            sp.GetRequiredService<ApexRig.Core.NvidiaDriver.IDiskSpace>(), sp.GetRequiredService<IRestorePoints>(), sp.GetRequiredService<IJournal>(),
            SecureDirectory.EnsureAdminOnly, ApexRig.Windows.AmdDriver.AmdInstallerLauncher.StartAsync));
        // Deep clean (Driver tab): offered only when the build enables it; an earlier deep clean is always finishable.
        s.AddSingleton(sp => new DeepCleanPreflight(new UncachedConditions(), new PendingRestart(), new BitLockerSuspend(),
            new SafeBoot(), new DeepCleanService(), new DeepCleanPlatform(new ApexRig.Windows.NvidiaDriver.DriverInstaller()),
            sp.GetRequiredService<IJournal>(), SecureDirectory.EnsureAdminOnly));
        s.AddSingleton(sp => new ApexRig.App.Nvidia.DeepCleanSupport(DeepCleanPreflight.EnabledInBuild, appExe, paths.IsPortable,
            new BitLockerSuspend(), new SafeBoot(), new DeepCleanService(), sp.GetRequiredService<IJournal>(), TimeProvider.System,
            () =>
            {
                var installer = new ApexRig.Windows.NvidiaDriver.DriverInstaller();
                var journal = sp.GetRequiredService<IJournal>();
                return new DeepCleanRunner(new SafeBoot(), new DeepCleanService(), new DeepCleanPlatform(installer),
                    DeepCleanFinishes.All(installer, journal), journal, TimeProvider.System, installedExe: paths.IsPortable ? null : appExe);
            },
            DeepCleanServiceRunning));
        s.AddSingleton<IShellControl>(_ => new ShellControl(user.User));
        s.AddSingleton<WindowsInfo>();
        s.AddSingleton<IWindowsInfo>(sp => sp.GetRequiredService<WindowsInfo>());
        s.AddSingleton<ICpuInfo>(DebugFakeCpu() ?? (ICpuInfo)CpuInfo.Shared);
        s.AddSingleton(_ => ApexRig.Core.Cpu.CpuReferences.LoadEmbedded());
        s.AddSingleton(sp => new LiveConditions(sp.GetRequiredService<ICpuInfo>(),
            sp.GetRequiredService<ApexRig.Core.Cpu.CpuReference>()));
        s.AddSingleton(sp =>
        {
            var checks = new CheckState(sp.GetRequiredService<ICpuInfo>(), sp.GetRequiredService<ApexRig.Core.Cpu.CpuReference>(),
                ApexRig.Core.Cpu.CheckCatalog.LoadEmbedded(), sp.GetRequiredService<LiveConditions>());
            sp.GetRequiredService<CatalogState>().Refreshed += (_, _) => checks.Refresh();   // re-run with the catalog
            return checks;
        });
        s.AddSingleton<ILiveConditions>(sp => sp.GetRequiredService<LiveConditions>());
        s.AddSingleton<IRestorePoints, RestorePoints>();
        s.AddSingleton<IJournal>(_ => new FileJournal(paths.JournalFile));
        s.AddSingleton<IActionHandler>(sp => new ActionDispatcher(
            sp.GetRequiredService<IRegistryAccess>(), sp.GetRequiredService<IServiceAccess>(),
            sp.GetRequiredService<IScheduledTaskAccess>(), sp.GetRequiredService<IPowerAccess>(), sp.GetRequiredService<INvidiaDrs>(),
            sp.GetRequiredService<IAmdSettings>(), sp.GetRequiredService<IAmdProfiles>(), sp.GetRequiredService<IIntelSettings>()));
        s.AddSingleton(sp => new BatchExecutor(
            sp.GetRequiredService<IActionHandler>(), sp.GetRequiredService<IJournal>(), sp.GetRequiredService<IRestorePoints>(),
            sp.GetRequiredService<IShellControl>(), user.User, sp.GetRequiredService<TimeProvider>()));
        s.AddSingleton<RevertService>();
        s.AddSingleton<ChangeSet>();
        s.AddSingleton(sp => new CatalogState(catalog, () =>
        {
            var conditions = sp.GetRequiredService<LiveConditions>();
            conditions.Reset();
            return new StateDetector(sp.GetRequiredService<IActionHandler>(), sp.GetRequiredService<IWindowsInfo>(), conditions, user.User);
        }, sp.GetRequiredService<IJournal>(), sp.GetServices<ApexRig.Core.Dynamic.IDynamicTweakSource>()));

        s.AddSingleton<CatalogLookup>();
        s.AddSingleton<DialogService>();
        s.AddSingleton<IDialogService>(sp => sp.GetRequiredService<DialogService>());
        s.AddSingleton<ApplyFlow>();
        s.AddSingleton(sp => new PendingBarViewModel(sp.GetRequiredService<CatalogState>(), sp.GetRequiredService<ChangeSet>(),
            sp.GetRequiredService<SettingsStore>(), () => sp.GetRequiredService<ApplyFlow>().RunAsync(sp.GetRequiredService<ChangeSet>())));
        PageRegistrations.Add(s);
        s.AddSingleton<MainWindowViewModel>();
        s.AddSingleton<MainWindow>();
        return builder.Build();
    }

    /// <summary>
    /// Debug builds only, for screenshots of the CPU categories and checks on hardware this PC doesn't have:
    /// <c>APEXRIG_FAKE_CPU=GenuineIntel|14th Gen Intel(R) Core(TM) i9-14900K|0x129|hybrid|</c>
    /// (vendor id | name | microcode | "hybrid" or empty | V-Cache service "true"/"false"/empty).
    /// </summary>
    private static ICpuInfo? DebugFakeCpu()
    {
#if DEBUG
        if (Environment.GetEnvironmentVariable("APEXRIG_FAKE_CPU") is not { Length: > 0 } spec) return null;
        var p = spec.Split('|');
        if (p.Length != 5) return null;
        uint? microcode = p[2].StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && uint.TryParse(p[2][2..], System.Globalization.NumberStyles.HexNumber, null, out var mc) ? mc : null;
        bool? vcache = bool.TryParse(p[4], out var v) ? v : null;
        var facts = new ApexRig.Core.Cpu.CpuFacts(ApexRig.Core.Cpu.CpuModel.VendorFrom(p[0]), p[1], microcode, p[3] == "hybrid", vcache);
        return new FixedCpu(facts);
#else
        return null;
#endif
    }

    private sealed class FixedCpu(ApexRig.Core.Cpu.CpuFacts facts) : ICpuInfo
    {
        public ApexRig.Core.Cpu.CpuFacts Facts => facts;
    }

    /// <summary>Live conditions read afresh every time (the shared instance caches until the catalog refreshes, so it could
    /// still say "plugged in" after the charger came out).</summary>
    private sealed class UncachedConditions : ILiveConditions
    {
        public bool IsTrue(string conditionId) => new LiveConditions().IsTrue(conditionId);
    }

    /// <summary>The <c>ApexRigDeepClean</c> service is running (or starting/stopping) right now.</summary>
    private static bool DeepCleanServiceRunning()
    {
        try
        {
            using var sc = new System.ServiceProcess.ServiceController(DeepCleanService.Name);
            return sc.Status != System.ServiceProcess.ServiceControllerStatus.Stopped;
        }
        catch (InvalidOperationException) { return false; }   // not registered
    }
}
