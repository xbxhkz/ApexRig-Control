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
