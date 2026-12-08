using System.Windows.Controls;
using ApexRig.App.Amd;

namespace ApexRig.App.Pages;

public partial class AmdPage : Page
{
    public AmdPage(AmdViewModel vm)
    {
        DataContext = vm;
        InitializeComponent();
    }
}
