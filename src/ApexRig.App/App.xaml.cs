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
    private string? _errorLog;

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
    public static void Report(Exception ex) => (Current as App)?.ReportCore(ex);

    private void ReportCore(Exception exception)
    {
        var nl = Environment.NewLine;
        try { if (_errorLog is not null) File.AppendAllText(_errorLog, $"[{DateTimeOffset.Now:O}] {exception}{nl}{nl}"); }
        catch (IOException) { }
        MessageBox.Show($"Something went wrong: {exception.Message}{nl}{nl}Details were saved to {_errorLog}.",
            "ApexRig-Control", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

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

        _host = Hosting.Build(AppContext.BaseDirectory, catalog);
        _errorLog = Path.Combine(_host.Services.GetRequiredService<ApexRig.Core.Storage.DataPaths>().Root, "error.log");
        DispatcherUnhandledException += OnUnhandled;
        var motion = _host.Services.GetRequiredService<ApexRig.App.Motion.MotionPolicy>();
        ApexRig.App.Motion.Motion.Policy = motion;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, _) => Dispatcher.Invoke(motion.Refresh);
        var window = _host.Services.GetRequiredService<MainWindow>();
        MainWindow = window;
        window.Show();
        await _host.Services.GetRequiredService<CatalogState>().RefreshAsync();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _host?.Dispose();
        base.OnExit(e);
    }

    private void Fatal(string message)
    {
        var sb = new StringBuilder(message);
        MessageBox.Show(sb.ToString(), "ApexRig-Control", MessageBoxButton.OK, MessageBoxImage.Error);
        Shutdown(1);
    }
}
