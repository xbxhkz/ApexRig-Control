using System.Windows.Controls;
using ApexRig.App.Tweaks;

namespace ApexRig.App.Pages;

public partial class TweaksPage : Page
{
    public TweaksPage(TweaksViewModel vm)
    {
        DataContext = vm;
        InitializeComponent();
    }
}
