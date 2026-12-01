using System.Windows;
using System.Windows.Controls;
using MotionHelper = ApexRig.App.Motion.Motion;

namespace ApexRig.App.Tweaks;

public partial class PendingBarView : UserControl
{
    public PendingBarView()
    {
        InitializeComponent();
        // Slides up when it appears (Visibility is bound to PendingBarViewModel.IsVisible).
        IsVisibleChanged += (_, e) => { if (e.NewValue is true) MotionHelper.FadeSlideIn(this); };
    }
}
