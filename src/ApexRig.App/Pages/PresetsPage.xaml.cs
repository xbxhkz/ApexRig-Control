using System.Windows;
using System.Windows.Controls;
using ApexRig.App.Presets;

namespace ApexRig.App.Pages;

public partial class PresetsPage : Page
{
    public PresetsPage(PresetsViewModel vm)
    {
        DataContext = vm;
        InitializeComponent();
    }

    private void TogglePreview(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PresetCardViewModel card }) card.IsExpanded = !card.IsExpanded;
    }
}
