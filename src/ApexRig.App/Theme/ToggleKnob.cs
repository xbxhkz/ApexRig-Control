using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using MotionHelper = ApexRig.App.Motion.Motion;

namespace ApexRig.App.Theme;

/// <summary>
/// Slides the toggle knob (template part PART_KnobHost) to 34 px when checked, 0 when not. With motion on it
/// is a 200 ms back-out spring and the "on" gradient cross-fades; with motion off it jumps. The click itself
/// is never delayed — IsChecked changes first, the animation follows.
/// </summary>
public static class ToggleKnob
{
    public const double Travel = 34;
    private static readonly Duration Slide = new(TimeSpan.FromMilliseconds(200));

    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(ToggleKnob), new PropertyMetadata(false, OnChanged));
    public static bool GetIsEnabled(DependencyObject d) => (bool)d.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject d, bool value) => d.SetValue(IsEnabledProperty, value);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ToggleButton t || e.NewValue is not true) return;
        t.Checked += (_, _) => Move(t, animate: true);
        t.Unchecked += (_, _) => Move(t, animate: true);
        t.Loaded += (_, _) => Move(t, animate: false);
    }

    private static void Move(ToggleButton t, bool animate)
    {
        if (t.Template?.FindName("PART_KnobHost", t) is not FrameworkElement host) return;
        if (host.RenderTransform is not TranslateTransform shift || shift.IsFrozen)
            host.RenderTransform = shift = new TranslateTransform();

        var target = t.IsChecked == true ? Travel : 0;
        var from = shift.X;
        shift.BeginAnimation(TranslateTransform.XProperty, null);
        shift.X = target;
        if (!animate || !MotionHelper.Enabled || from == target) return;

        shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(from, target, Slide)
        {
            EasingFunction = new BackEase { Amplitude = 0.3, EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop,
        });
        if (t.Template.FindName("PART_KnobOn", t) is UIElement on)
            on.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(target > 0 ? 0 : 1, target > 0 ? 1 : 0, Slide)
            { FillBehavior = FillBehavior.Stop });
    }
}
