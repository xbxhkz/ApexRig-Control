using System.Windows;
using System.Windows.Controls;
using ApexRig.App.Nvidia;

namespace ApexRig.App.Pages;

public partial class NvidiaPage : Page
{
    private readonly NvidiaViewModel _vm;

    private readonly DriverViewModel _driver;

    public NvidiaPage(NvidiaViewModel vm, DriverViewModel driver)
    {
        _vm = vm;
        _driver = driver;
        DataContext = vm;
        InitializeComponent();
        DriverTab.DataContext = driver;
    }

    /// <summary>The changed-profiles scan reads every profile, so it only runs when the Games tab is first opened.</summary>
    private void OnTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != Tabs) return;
        if (Tabs.SelectedItem == DriverTab)
        {
            _driver.TabOpened();   // deep clean off every time; an earlier deep clean's state looked at again
            // NVIDIA's driver service is only asked when the Driver tab is opened.
            if (_driver.IsAvailable && _driver.Releases.Count == 0 && !_driver.IsLoading) _driver.LoadReleasesCommand.Execute(null);
            return;
        }
        if (Tabs.SelectedIndex != 2) return;
        if (_vm.ChangedGames.Count == 0 && !_vm.ChangedGamesLoading) _vm.LoadChangedGamesCommand.Execute(null);
    }

    private void OnLogChanged(object sender, TextChangedEventArgs e) => ((TextBox)sender).ScrollToEnd();

    private void OpenGame(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string profile })
        {
            _vm.OpenGameCommand.Execute(profile);
            Tabs.SelectedIndex = 0;   // show it in Explore
        }
    }
}
