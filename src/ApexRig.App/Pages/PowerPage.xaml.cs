using System.Windows.Controls;
using ApexRig.App.Power;

namespace ApexRig.App.Pages;

public partial class PowerPage : Page
{
    public PowerPage(PowerViewModel vm)
    {
        DataContext = vm;
        InitializeComponent();
    }
}
