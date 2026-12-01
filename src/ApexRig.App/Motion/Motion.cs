using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace ApexRig.App.Motion;

/// <summary>
/// Every animation in the app goes through here (Phase 2 spec §6.5). Each helper first writes the final
/// state as the element's real value, then — only if motion is enabled — plays a From→final animation that
/// stops at the end. So with motion off (or no policy) the UI is instantly in its end state, and nothing can
/// be left half-faded.
/// </summary>
public static class Motion
{
    public static readonly TimeSpan EnterDuration = TimeSpan.FromMilliseconds(220);
    public static readonly TimeSpan StaggerItemDuration = TimeSpan.FromMilliseconds(180);
    public static readonly TimeSpan StaggerStep = TimeSpan.FromMilliseconds(25);
    public const int MaxStaggered = 12;
    public static readonly TimeSpan HoverDuration = TimeSpan.FromMilliseconds(120);
    public static readonly TimeSpan CountUpDuration = TimeSpan.FromMilliseconds(600);
    public static readonly TimeSpan GrowDuration = TimeSpan.FromMilliseconds(500);

    public static MotionPolicy? Policy { get; set; }

    public static bool Enabled => Policy?.Enabled == true;

    private static readonly IEasingFunction CubicOut = new CubicEase { EasingMode = EasingMode.EaseOut };

    public static void FadeSlideIn(FrameworkElement e, TimeSpan delay = default) => FadeSlideIn(e, delay, EnterDuration);

    private static void FadeSlideIn(FrameworkElement e, TimeSpan delay, TimeSpan duration)
    {
        var shift = EnsureTranslate(e);
        e.Opacity = 1;
        shift.Y = 0;
        if (!Enabled) return;
        e.BeginAnimation(UIElement.OpacityProperty, Anim(0, 1, duration, delay));
        shift.BeginAnimation(TranslateTransform.YProperty, Anim(12, 0, duration, delay));
    }

    public static void Stagger(IEnumerable<FrameworkElement> items)
    {
        var i = 0;
        foreach (var item in items)
        {
            if (i < MaxStaggered) FadeSlideIn(item, TimeSpan.FromTicks(StaggerStep.Ticks * i), StaggerItemDuration);
            else { item.Opacity = 1; EnsureTranslate(item).Y = 0; }
            i++;
        }
    }

    public static void CountUp(TextBlock t, double target, string format = "N0")
    {
        string Text(double v) => v.ToString(format, CultureInfo.CurrentCulture);
        t.Text = Text(target);
        if (!Enabled || target == 0) return;

        var started = DateTime.UtcNow;
        var timer = new DispatcherTimer(DispatcherPriority.Render, t.Dispatcher) { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += (_, _) =>
        {
            var p = (DateTime.UtcNow - started) / CountUpDuration;
            if (p >= 1 || !Enabled) { timer.Stop(); t.Text = Text(target); return; }
            t.Text = Text(Math.Round(target * Easing.CubicOut(p)));
        };
        t.Text = Text(0);
        timer.Start();
    }

    public static void GrowWidth(FrameworkElement e, double target, TimeSpan delay = default)
    {
        e.Width = target;
        if (!Enabled) return;
        e.BeginAnimation(FrameworkElement.WidthProperty, Anim(0, target, GrowDuration, delay));
    }

    // ---- attached behaviours for XAML ----

    public static readonly DependencyProperty EnterOnLoadProperty = DependencyProperty.RegisterAttached(
        "EnterOnLoad", typeof(bool), typeof(Motion), new PropertyMetadata(false, OnEnterOnLoadChanged));
    public static bool GetEnterOnLoad(DependencyObject d) => (bool)d.GetValue(EnterOnLoadProperty);
    public static void SetEnterOnLoad(DependencyObject d, bool value) => d.SetValue(EnterOnLoadProperty, value);

    private static void OnEnterOnLoadChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is FrameworkElement fe && e.NewValue is true) fe.Loaded += (_, _) => FadeSlideIn(fe);
    }

    public static readonly DependencyProperty HoverLiftProperty = DependencyProperty.RegisterAttached(
        "HoverLift", typeof(bool), typeof(Motion), new PropertyMetadata(false, OnHoverLiftChanged));
    public static bool GetHoverLift(DependencyObject d) => (bool)d.GetValue(HoverLiftProperty);
    public static void SetHoverLift(DependencyObject d, bool value) => d.SetValue(HoverLiftProperty, value);

    private static void OnHoverLiftChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement fe || e.NewValue is not true) return;
        fe.MouseEnter += (_, _) => Lift(fe, -2, true);
        fe.MouseLeave += (_, _) => Lift(fe, 0, false);
    }

    private static void Lift(FrameworkElement fe, double y, bool hover)
    {
        var shift = EnsureTranslate(fe);
        if (fe is Border b)
            b.Background = (Brush)Application.Current.Resources[hover ? "GlassFillHoverBrush" : "GlassFillBrush"];
        if (!Enabled) { shift.BeginAnimation(TranslateTransform.YProperty, null); shift.Y = y; return; }
        shift.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(y, new Duration(HoverDuration)) { EasingFunction = CubicOut });
    }

    // ---- helpers ----

    private static DoubleAnimation Anim(double from, double to, TimeSpan duration, TimeSpan delay) => new(from, to, new Duration(duration))
    {
        BeginTime = delay,
        EasingFunction = CubicOut,
        FillBehavior = FillBehavior.Stop, // returns to the real (final) value set beforehand
    };

    private static TranslateTransform EnsureTranslate(FrameworkElement e)
    {
        if (e.RenderTransform is TranslateTransform t && !t.IsFrozen) return t;
        var created = new TranslateTransform();
        e.RenderTransform = created;
        return created;
    }
}
