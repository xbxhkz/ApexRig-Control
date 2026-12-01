using System.Windows;
using ApexRig.App.Apply;
using ApexRig.App.Pages;
using ApexRig.App.Services;
using ApexRig.App.Tweaks;
using ApexRig.Core.Catalog;
using ApexRig.Core.Platform;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace ApexRig.App.Shell;

public partial class MainWindow : FluentWindow
{

    public MainWindow(MainWindowViewModel vm, IServiceProvider services, SettingsStore settings, IRegistryAccess registry,
        PendingBarViewModel pendingBar, TweaksViewModel tweaks, DialogService dialogs)
    {
        DataContext = vm;
        InitializeComponent();

        RootNavigation.SetServiceProvider(services);
        dialogs.Host = DialogHost;
        Loaded += (_, _) =>
        {
            ApplicationThemeManager.Apply(ApplicationTheme.Dark, WindowBackdropType.Mica, true);
            RootNavigation.Navigate(typeof(DashboardPage));
        };
        vm.AdvancedIntroRequested += (_, _) => ShowAdvancedIntro();

        PendingBarHost.Content = new PendingBarView { DataContext = pendingBar };
        pendingBar.ReviewRequested += (_, _) =>
        {
            tweaks.PendingOnly = true;
            RootNavigation.Navigate(typeof(TweaksPage));
        };
    }

    public Wpf.Ui.Controls.ContentDialogHost Dialogs => DialogHost;

    private async void ShowAdvancedIntro()
    {
        var dialog = new Wpf.Ui.Controls.ContentDialog(DialogHost)
        {
            Title = "Advanced mode",
            Content = new System.Windows.Controls.TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 460,
                Text = "Advanced mode shows tweaks that can switch off Windows features you may rely on — Wi-Fi, " +
                       "Bluetooth, search, printing, security protections and more.\n\n" +
                       "Amber tweaks show a warning before they apply. Red (Critical) tweaks can stop Windows from " +
                       "starting; they need a restore point and an explicit confirmation, and explain how to recover.\n\n" +
                       "Every change is recorded and can be reverted from History & Restore.",
            },
            CloseButtonText = "Got it",
        };
        await dialog.ShowAsync();
    }
}
