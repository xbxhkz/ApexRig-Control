using System.Windows.Controls;

namespace ApexRig.App.Pages;

public partial class HistoryPage : Page
{
    public HistoryPage(HistoryViewModel vm)
    {
        DataContext = vm;
        InitializeComponent();
    }
}
