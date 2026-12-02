using System.Windows;
using System.Windows.Controls;
using ApexRig.App.Interrupts;
using ApexRig.Core.Dynamic;

namespace ApexRig.App.Pages;

public partial class InterruptsPage : Page
{
    private readonly InterruptsViewModel _vm;

    public InterruptsPage(InterruptsViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
    }

    /// <summary>The priority picker sits beside its own Stage button; the command takes (row, priority).</summary>
    private void StagePriority(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: DeviceRow row, Parent: DockPanel panel }) return;
        var box = panel.Children.OfType<ComboBox>().FirstOrDefault();
        if (box?.SelectedItem is not InterruptPriority p) return;
        if (_vm.StagePriorityCommand.CanExecute((row, p))) _vm.StagePriorityCommand.Execute((row, p));
    }
}
