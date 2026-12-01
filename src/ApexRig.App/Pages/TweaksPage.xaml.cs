using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ApexRig.App.Tweaks;
using MotionHelper = ApexRig.App.Motion.Motion;

namespace ApexRig.App.Pages;

public partial class TweaksPage : Page
{
    private bool _shown;

    public TweaksPage(TweaksViewModel vm)
    {
        DataContext = vm;
        InitializeComponent();
        // Stagger only the first time the list appears; scrolling never re-animates (spec §6.5).
        Loaded += (_, _) =>
        {
            if (_shown) return;
            _shown = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                var realized = Enumerable.Range(0, CardList.Items.Count)
                    .Select(i => CardList.ItemContainerGenerator.ContainerFromIndex(i))
                    .OfType<FrameworkElement>()
                    .ToList();
                MotionHelper.Stagger(realized);
            });
        };
    }
}
