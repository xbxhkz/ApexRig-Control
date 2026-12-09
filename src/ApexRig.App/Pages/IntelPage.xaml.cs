using System.Windows.Controls;
using ApexRig.App.Intel;

namespace ApexRig.App.Pages;

public partial class IntelPage : Page
{
    public IntelPage(IntelViewModel vm, IntelDriverViewModel driver)
    {
        DataContext = vm;
        InitializeComponent();
        DriverTab.DataContext = driver;
    }

    private void OnLogChanged(object sender, TextChangedEventArgs e) => ((TextBox)sender).ScrollToEnd();
}
