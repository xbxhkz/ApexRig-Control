using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;
using ApexRig.App.Apply;
using ApexRig.App.Pages;
using ApexRig.App.Tweaks;
using Microsoft.Extensions.DependencyInjection;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using MotionHelper = ApexRig.App.Motion.Motion;

namespace ApexRig.App.Shell;

public partial class MainWindow : FluentWindow
{
    private readonly IServiceProvider _services;
    private IReadOnlyList<NavItem> _main = [];
    private bool _syncingSelection;

    public MainWindow(MainWindowViewModel vm, IServiceProvider services,
        PendingBarViewModel pendingBar, TweaksViewModel tweaks, DialogService dialogs, DashboardViewModel dashboard)
    {
        _services = services;
        DataContext = vm;
        InitializeComponent();

        dialogs.Host = DialogHost;
        var nvidia = services.GetRequiredService<ApexRig.Core.Platform.INvidiaDrs>().IsAvailable;
        var amd = services.GetRequiredService<ApexRig.App.Amd.AmdViewModel>().IsAvailable;
        var intel = services.GetRequiredService<ApexRig.App.Intel.IntelViewModel>();
        SetMain(ShellNavigation.MainFor(nvidia, amd, intel.IsAvailable));
        // The Settings switch "Show the Intel graphics page" applies at once: rebuild the sidebar when it changes.
        intel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ApexRig.App.Intel.IntelViewModel.IsAvailable))
                SetMain(ShellNavigation.MainFor(nvidia, amd, intel.IsAvailable));
        };
        FooterNav.ItemsSource = ShellNavigation.Footer;
        MainNav.SelectionChanged += (_, e) => OnNavSelected(MainNav, FooterNav, e);
        FooterNav.SelectionChanged += (_, e) => OnNavSelected(FooterNav, MainNav, e);
        PageHost.Navigated += OnNavigated;

        Loaded += (_, _) =>
        {
            ApplicationThemeManager.Apply(ApplicationTheme.Dark, WindowBackdropType.None, false);
            Navigate(typeof(DashboardPage));
        };
        vm.AdvancedIntroRequested += (_, _) => ShowAdvancedIntro();

        PendingBarHost.Content = new PendingBarView { DataContext = pendingBar };
        pendingBar.ReviewRequested += (_, _) =>
        {
            tweaks.PendingOnly = true;
            Navigate(typeof(TweaksPage));
        };
        dashboard.OpenCategoryRequested += (_, category) =>
        {
            tweaks.PendingOnly = false;
            tweaks.SelectedCategory = category;
            Navigate(typeof(TweaksPage));
        };
    }

    public Wpf.Ui.Controls.ContentDialogHost Dialogs => DialogHost;

    /// <summary>Replaces the main sidebar items, keeping the selected item selected when it is still there.</summary>
    private void SetMain(IReadOnlyList<NavItem> items)
    {
        var selected = MainNav.SelectedItem as NavItem;
        _main = items;
        _syncingSelection = true;
        MainNav.ItemsSource = _main;
        MainNav.SelectedItem = selected is not null && _main.Contains(selected) ? selected : null;
        _syncingSelection = false;
    }

    public void Navigate(Type pageType)
    {
        var item = _main.Concat(ShellNavigation.Footer).FirstOrDefault(n => n.PageType == pageType);
        _syncingSelection = true;
        MainNav.SelectedItem = _main.Contains(item!) ? item : null;
        FooterNav.SelectedItem = ShellNavigation.Footer.Contains(item!) ? item : null;
        _syncingSelection = false;
        Show(pageType);
    }

    private void Show(Type pageType)
    {
        try { PageHost.Navigate(_services.GetRequiredService(pageType)); }
        catch (Exception ex) { App.Report(ex); }
    }

    private void OnNavSelected(ListBox source, ListBox other, SelectionChangedEventArgs e)
    {
        if (_syncingSelection || source.SelectedItem is not NavItem item) return;
        _syncingSelection = true;
        other.SelectedItem = null;
        _syncingSelection = false;
        Show(item.PageType);
    }

    private void OnNavigated(object sender, NavigationEventArgs e)
    {
        // Keep only the current page; pages are singletons, so the journal is just memory.
        while (PageHost.CanGoBack) PageHost.RemoveBackEntry();
        if (e.Content is FrameworkElement page) MotionHelper.FadeSlideIn(page);
    }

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
        await DialogStyling.Apply(dialog).ShowAsync();
    }
}
