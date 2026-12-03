using System.Text;
using System.Windows;
using ApexRig.App.Services;
using ApexRig.App.Shell;
using ApexRig.Core.Catalog;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ApexRig.App;

public partial class App : Application
{
    private IHost? _host;
    private ErrorReporter? _errors;

    /// <summary>
    /// Last line of defence: log the full exception next to the journal and tell the user, instead of a silent
    /// blank window or a crash. The app keeps running; nothing is applied by this path.
    /// </summary>
    private void OnUnhandled(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        Report(e.Exception);
    }

    /// <summary>Logs and shows an unexpected error without closing the app.</summary>
    public static void Report(Exception ex) => (Current as App)?._errors?.Report(ex);

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // The deep-clean boot service (LocalSystem, before sign-in): no window, no host, no catalog.
        if (DeepCleanServiceHost.StatePathFrom(e.Args) is { } deepCleanState)
        {
            if (deepCleanState.Length > 0) System.ServiceProcess.ServiceBase.Run(new DeepCleanServiceHost(deepCleanState));
            Shutdown(deepCleanState.Length > 0 ? 0 : 1);
            return;
        }

        TweakCatalog catalog;
        try
        {
            catalog = CatalogLoader.LoadEmbedded();
            var errors = CatalogValidator.Validate(catalog, KnownConditions.All);
            if (errors.Count > 0)
            {
                Fatal("The built-in tweak catalog failed validation, so ApexRig-Control will not start:\n\n" +
                      string.Join("\n", errors.Take(30).Select(x => $"• {x.TweakId}: {x.Message} [{x.Rule}]")));
                return;
            }
        }
        catch (CatalogLoadException ex)
        {
            Fatal("The built-in tweak catalog could not be read:\n\n" + ex.Message);
            return;
        }

        if (e.Args.Contains(SelfTest.Switch, StringComparer.OrdinalIgnoreCase))
        {
            Shutdown(RunSelfTest(catalog));
            return;
        }

        _host = Hosting.Build(AppInfo.ExeDirectory, catalog);
        _errors = new ErrorReporter(
            Path.Combine(_host.Services.GetRequiredService<ApexRig.Core.Storage.DataPaths>().Root, "error.log"),
            message => MessageBox.Show(message, "ApexRig-Control", MessageBoxButton.OK, MessageBoxImage.Warning),
            TimeProvider.System);
        DispatcherUnhandledException += OnUnhandled;
        var motion = _host.Services.GetRequiredService<ApexRig.App.Motion.MotionPolicy>();
        ApexRig.App.Motion.Motion.Policy = motion;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, _) => Dispatcher.Invoke(motion.Refresh);
        var window = _host.Services.GetRequiredService<MainWindow>();
        MainWindow = window;
        window.Show();
        await _host.Services.GetRequiredService<CatalogState>().RefreshAsync();
        await _host.Services.GetRequiredService<UpdateService>().CheckOnStartupAsync(CancellationToken.None);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _host?.Dispose();
        base.OnExit(e);
    }

    /// <summary>Packaging smoke check: no window, nothing applied, data only in the portable folder.</summary>
    private static int RunSelfTest(TweakCatalog catalog)
    {
        // Check portability BEFORE building the host: building it for an installed layout secures %ProgramData%.
        var paths = ApexRig.Core.Storage.DataPaths.Resolve(AppInfo.ExeDirectory,
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
        if (!paths.IsPortable) return SelfTest.NotPortable;

        var log = new List<string>();
        int code;
        try
        {
            using var host = Hosting.Build(AppInfo.ExeDirectory, catalog);
            var ui = new List<Type> { typeof(MainWindow) };
            ui.AddRange(ShellNavigation.Main.Concat(ShellNavigation.Footer).Select(n => n.PageType));
            var sampler = host.Services.GetRequiredService<ApexRig.Windows.Metrics.IDpcIsrSampler>();
            code = SelfTest.Run(host.Services, paths, ui, ProbeTraceEventNatives,
                d => SelfTest.ClassifyEtw(sampler.Run(d, CancellationToken.None).UnavailableReason),
                () => ProbeNvidia(host.Services), log.Add);
        }
        catch (Exception ex)
        {
            log.Add($"FAIL host: {ex}");
            code = SelfTest.StepFailed;
        }
        try
        {
            Directory.CreateDirectory(paths.Root);
            File.WriteAllLines(Path.Combine(paths.Root, "selftest.log"), log);
        }
        catch (IOException) { }
        return code;
    }

    /// <summary>TraceEvent loads amd64\KernelTraceControl.dll and msdia140.dll from the app's (extraction) folder.</summary>
    private static string? ProbeTraceEventNatives()
    {
        foreach (var name in new[] { "KernelTraceControl.dll", "msdia140.dll" })
        {
            var path = Path.Combine(AppContext.BaseDirectory, "amd64", name);
            if (!File.Exists(path)) return $@"amd64\{name} is missing from the package";
            if (!System.Runtime.InteropServices.NativeLibrary.TryLoad(path, out var handle)) return $@"amd64\{name} would not load";
            System.Runtime.InteropServices.NativeLibrary.Free(handle);
        }
        return null;
    }

    private static NvidiaProbeResult ProbeNvidia(IServiceProvider services)
    {
        var drs = services.GetRequiredService<ApexRig.Core.Platform.INvidiaDrs>();
        if (!drs.IsAvailable) return new NvidiaProbeResult(false, drs.UnavailableReason);
        try
        {
            services.GetRequiredService<ApexRig.Core.Dynamic.NvidiaTweakSource>();
            return string.IsNullOrEmpty(drs.GlobalProfileName())
                ? new NvidiaProbeResult(true, "the global profile has no name")
                : new NvidiaProbeResult(true, null);
        }
        catch (Exception ex) { return new NvidiaProbeResult(true, ex.Message); }
    }

    private void Fatal(string message)
    {
        var sb = new StringBuilder(message);
        MessageBox.Show(sb.ToString(), "ApexRig-Control", MessageBoxButton.OK, MessageBoxImage.Error);
        Shutdown(1);
    }
}
