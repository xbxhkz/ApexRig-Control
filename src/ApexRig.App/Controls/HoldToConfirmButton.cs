using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ApexRig.App.Controls;

/// <summary>
/// A deliberate confirmation: the user must hold the mouse button (or Space) for <see cref="HoldTime"/>.
/// Releasing early resets the progress. Used for Critical tweaks.
/// </summary>
public sealed class HoldToConfirmButton : Border
{
    private readonly ProgressBar _progress;
    private readonly TextBlock _label;
    private readonly DispatcherTimer _timer;
    private DateTime _started;
    private bool _confirmed;

    public HoldToConfirmButton(string text)
    {
        HoldTime = TimeSpan.FromSeconds(3);
        Focusable = true;
        Cursor = Cursors.Hand;
        CornerRadius = new CornerRadius(10);
        Background = (Brush)Application.Current.Resources["GlassFillBrush"];
        BorderThickness = new Thickness(1);
        BorderBrush = (Brush)Application.Current.Resources["TierCriticalBrush"];
        Height = 40;
        MinWidth = 260;
        AutomationProperties_SetName(text);

        _progress = new ProgressBar
        {
            Minimum = 0, Maximum = 1, Value = 0, Height = double.NaN,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Foreground = (Brush)Application.Current.Resources["TierCriticalBrush"],
        };
        _label = new TextBlock
        {
            Text = text, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            FontWeight = FontWeights.SemiBold,
        };
        var grid = new Grid();
        grid.Children.Add(_progress);
        grid.Children.Add(_label);
        Child = grid;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        _timer.Tick += (_, _) => Tick();

        MouseLeftButtonDown += (_, e) => { Start(); CaptureMouse(); e.Handled = true; };
        MouseLeftButtonUp += (_, _) => { Stop(); ReleaseMouseCapture(); };
        LostMouseCapture += (_, _) => Stop();
        KeyDown += (_, e) => { if (e.Key == Key.Space && !e.IsRepeat) Start(); };
        KeyUp += (_, e) => { if (e.Key == Key.Space) Stop(); };
    }

    public TimeSpan HoldTime { get; set; }

    public event EventHandler? Confirmed;

    private void AutomationProperties_SetName(string name) =>
        System.Windows.Automation.AutomationProperties.SetName(this, name + " (hold for 3 seconds)");

    private void Start()
    {
        if (_confirmed) return;
        _started = DateTime.UtcNow;
        _timer.Start();
    }

    private void Stop()
    {
        if (_confirmed) return;
        _timer.Stop();
        _progress.Value = 0;
    }

    private void Tick()
    {
        var p = (DateTime.UtcNow - _started) / HoldTime;
        _progress.Value = Math.Min(1, p);
        if (p < 1) return;
        _timer.Stop();
        _confirmed = true;
        _label.Text = "Confirmed";
        Confirmed?.Invoke(this, EventArgs.Empty);
    }
}
