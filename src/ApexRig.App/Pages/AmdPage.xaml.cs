using System.Windows.Controls;
using ApexRig.App.Amd;

namespace ApexRig.App.Pages;

public partial class AmdPage : Page
{
    private readonly AmdDriverViewModel _driver;

    public AmdPage(AmdViewModel vm, AmdDriverViewModel driver)
    {
        _driver = driver;
        DataContext = vm;
        InitializeComponent();
        DriverTab.DataContext = driver;
    }

    /// <summary>AMD's site is only asked when the Driver tab is opened.</summary>
    private void OnTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source == Tabs && Tabs.SelectedItem == DriverTab) _driver.TabOpened();
    }

    private void OnLogChanged(object sender, TextChangedEventArgs e) => ((TextBox)sender).ScrollToEnd();
}
