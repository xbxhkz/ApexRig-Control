using System.Windows.Controls;

namespace ApexRig.App.Pages;

public partial class DashboardPage : Page
{
    public DashboardPage(DashboardViewModel vm)
    {
        DataContext = vm;
        InitializeComponent();
    }
}
