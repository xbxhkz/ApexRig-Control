using System.Windows.Controls;
using ApexRig.App.Intel;

namespace ApexRig.App.Pages;

public partial class IntelPage : Page
{
    public IntelPage(IntelViewModel vm)
    {
        DataContext = vm;
        InitializeComponent();
    }
}
