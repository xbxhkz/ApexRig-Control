using System.Windows;
using System.Windows.Controls;
using ApexRig.App.Nvidia;

namespace ApexRig.App.Pages;

public partial class NvidiaPage : Page
{
    private readonly NvidiaViewModel _vm;

    public NvidiaPage(NvidiaViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
    }

    /// <summary>The changed-profiles scan reads every profile, so it only runs when the Games tab is first opened.</summary>
    private void OnTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != Tabs || Tabs.SelectedIndex != 2) return;
        if (_vm.ChangedGames.Count == 0 && !_vm.ChangedGamesLoading) _vm.LoadChangedGamesCommand.Execute(null);
    }

    private void OpenGame(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string profile })
        {
            _vm.OpenGameCommand.Execute(profile);
            Tabs.SelectedIndex = 0;   // show it in Explore
        }
    }
}
