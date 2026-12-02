using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using ApexRig.App.Theme;

namespace ApexRig.App.Motion;

/// <summary>
/// The app-drawn background (Phase 2 spec §6.2): a navy gradient with soft violet/blue light ribbons.
/// Ribbons are generated from a fixed seed, blurred once and bitmap-cached; only their transforms animate,
/// so the drift is cheap. With motion off the ribbons stay still.
/// </summary>
public sealed class StreakBackground : Grid
{
    public const int Seed = 2026;

    /// <summary>40–60 s drifts look identical at 20 fps; 60 fps would redraw the whole window 3× as often.</summary>
    public const int DriftFrameRate = 20;
    private const int RibbonCount = 5;
    private const double RefWidth = 1600, RefHeight = 1000;

    /// <param name="Points">Four bezier points, normalized to the window (x may overhang -0.2..1.2).</param>
    public sealed record Ribbon(IReadOnlyList<Point> Points, Color Color, double Thickness, double Opacity, int Layer);

    private readonly List<(FrameworkElement Host, TranslateTransform Move, RotateTransform Turn)> _layers = [];
    private Storyboard? _drift;
    private bool _active = true;
    private Window? _window;

    /// <summary>The running drift storyboard (null when still). Exposed for tests.</summary>
    internal Storyboard? Drift => _drift;

    public StreakBackground()
    {
        Background = (Brush)Application.Current?.TryFindResource("BackgroundGradientBrush")! ?? new SolidColorBrush(ThemeTokens.BgTop);
        IsHitTestVisible = false;
        ClipToBounds = true;
        var ribbons = Generate(Seed, RibbonCount);
        for (var layer = 0; layer < 2; layer++) Children.Add(BuildLayer(ribbons.Where(r => r.Layer == layer)));

        Loaded += (_, _) =>
        {
            _window = Window.GetWindow(this);
            if (_window is not null)
            {
                _window.Activated += OnWindowStateChanged;
                _window.Deactivated += OnWindowStateChanged;
                _window.StateChanged += OnWindowStateChanged;
            }
            if (Motion.Policy is { } p) p.Changed += OnPolicyChanged;
            UpdateDrift();
        };
        Unloaded += (_, _) =>
        {
            if (Motion.Policy is { } p) p.Changed -= OnPolicyChanged;
            if (_window is not null)
            {
                _window.Activated -= OnWindowStateChanged;
                _window.Deactivated -= OnWindowStateChanged;
                _window.StateChanged -= OnWindowStateChanged;
            }
            _drift?.Stop(this);
        };
    }

    public static IReadOnlyList<Ribbon> Generate(int seed, int count)
    {
        var rnd = new Random(seed);
        Color[] palette = [ThemeTokens.StreakViolet, ThemeTokens.StreakBlue, ThemeTokens.StreakViolet, ThemeTokens.StreakMagenta, ThemeTokens.StreakBlue];
        double Range(double lo, double hi) => lo + rnd.NextDouble() * (hi - lo);
        var ribbons = new List<Ribbon>(count);
        for (var i = 0; i < count; i++)
        {
            var y0 = Range(0.25, 0.9);
            var y3 = Math.Clamp(y0 + Range(-0.45, 0.25), 0.05, 0.95);
            Point[] pts =
            [
                new(Range(-0.2, -0.05), y0),
                new(Range(0.2, 0.45), Math.Clamp(y0 + Range(-0.35, 0.15), 0, 1)),
                new(Range(0.55, 0.8), Math.Clamp(y3 + Range(-0.2, 0.3), 0, 1)),
                new(Range(1.05, 1.2), y3),
            ];
            ribbons.Add(new Ribbon(pts, palette[i % palette.Length], Math.Round(Range(40, 140)), Range(0.6, 1.0), i % 2));
        }
        return ribbons;
    }

    /// <summary>Drift only while the window is visible and focused; minimized or background windows stay still.</summary>
    public void SetActive(bool active)
    {
        if (_active == active && (_drift is not null) == (active && Motion.Enabled)) return;
        _active = active;
        UpdateDrift();
    }

    private void OnWindowStateChanged(object? sender, EventArgs e) =>
        SetActive(_window is { IsActive: true, WindowState: not WindowState.Minimized });

    private FrameworkElement BuildLayer(IEnumerable<Ribbon> ribbons)
    {
        var group = new DrawingGroup();
        // A transparent frame keeps every layer the same size so Stretch maps 0..1 consistently.
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, RefWidth, RefHeight))));
        foreach (var r in ribbons)
        {
            Point P(int i) => new(r.Points[i].X * RefWidth, r.Points[i].Y * RefHeight);
            var fig = new PathFigure { StartPoint = P(0) };
            fig.Segments.Add(new BezierSegment(P(1), P(2), P(3), true));
            var stroke = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
            stroke.GradientStops.Add(new GradientStop(Color.FromArgb(0, r.Color.R, r.Color.G, r.Color.B), 0));
            stroke.GradientStops.Add(new GradientStop(r.Color, 0.45));
            stroke.GradientStops.Add(new GradientStop(Color.FromArgb(0, r.Color.R, r.Color.G, r.Color.B), 1));
            var pen = new Pen(stroke, r.Thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            group.Children.Add(new GeometryDrawing(null, pen, new PathGeometry([fig])) );
        }
        group.Opacity = 0.9;
        group.Freeze();

        var move = new TranslateTransform();
        var turn = new RotateTransform(0, 0.5, 0.5);
        // The blur lives on the child so the cache on the host definitely includes it: the blurred layer is
        // rendered once and only the host's transform changes while drifting.
        var image = new Image
        {
            Source = new DrawingImage(group),
            Stretch = Stretch.Fill,
            Effect = new BlurEffect { Radius = 80, RenderingBias = RenderingBias.Performance },
        };
        var host = new Border
        {
            Child = image,
            Margin = new Thickness(-80),
            CacheMode = new BitmapCache { RenderAtScale = 0.5 },
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new TransformGroup { Children = [turn, move] },
        };
        _layers.Add((host, move, turn));
        return host;
    }

    private void OnPolicyChanged(object? sender, EventArgs e) => Dispatcher.Invoke(UpdateDrift);

    private void UpdateDrift()
    {
        _drift?.Stop(this);
        _drift = null;
        foreach (var (_, move, turn) in _layers) { move.X = 0; turn.Angle = 0; }
        if (!Motion.Enabled || !_active) return;

        _drift = new Storyboard();
        Timeline.SetDesiredFrameRate(_drift, DriftFrameRate);
        var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
        for (var i = 0; i < _layers.Count; i++)
        {
            var seconds = i == 0 ? 40 : 55;
            var dir = i == 0 ? 1 : -1;
            var x = new DoubleAnimation(-40 * dir, 40 * dir, TimeSpan.FromSeconds(seconds))
            { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease };
            Storyboard.SetTarget(x, _layers[i].Host);
            Storyboard.SetTargetProperty(x, new PropertyPath("RenderTransform.Children[1].X"));
            var r = new DoubleAnimation(-2.5 * dir, 2.5 * dir, TimeSpan.FromSeconds(seconds * 1.3))
            { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease };
            Storyboard.SetTarget(r, _layers[i].Host);
            Storyboard.SetTargetProperty(r, new PropertyPath("RenderTransform.Children[0].Angle"));
            _drift.Children.Add(x);
            _drift.Children.Add(r);
        }
        _drift.Begin(this, true);
    }
}
