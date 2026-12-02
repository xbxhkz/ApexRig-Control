using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ApexRig.App.Motion;
using ApexRig.App.Services;
using ApexRig.App.Theme;
using ApexRig.Core.Storage;
using MotionHelper = ApexRig.App.Motion.Motion;

namespace ApexRig.App.Tests.Motion;

public class EasingTests
{
    [Fact]
    public void CubicOut_endpoints_and_monotonic()
    {
        Easing.CubicOut(0).ShouldBe(0);
        Easing.CubicOut(1).ShouldBe(1);
        for (var t = 0.1; t <= 1.0001; t += 0.1) Easing.CubicOut(t).ShouldBeGreaterThan(Easing.CubicOut(t - 0.1));
    }

    [Fact]
    public void BackOut_overshoots_then_settles_at_1()
    {
        Easing.BackOut(1).ShouldBe(1, 1e-9);
        Enumerable.Range(1, 99).Select(i => Easing.BackOut(i / 100.0)).Max().ShouldBeGreaterThan(1);
    }
}

public class StreakBackgroundTests
{
    [Fact]
    public void Generate_is_deterministic_for_seed() =>
        StreakBackground.Generate(StreakBackground.Seed, 5).ShouldBe(StreakBackground.Generate(StreakBackground.Seed, 5), new RibbonComparer());

    [Fact]
    public void Generate_count_and_colors_come_from_streak_tokens()
    {
        var ribbons = StreakBackground.Generate(StreakBackground.Seed, 5);
        ribbons.Count.ShouldBe(5);
        ribbons.ShouldAllBe(r => r.Color == ThemeTokens.StreakViolet || r.Color == ThemeTokens.StreakBlue || r.Color == ThemeTokens.StreakMagenta);
    }

    [Fact]
    public void Generate_points_are_normalized() =>
        StreakBackground.Generate(StreakBackground.Seed, 5).SelectMany(r => r.Points)
            .ShouldAllBe(p => p.X >= -0.2 && p.X <= 1.2 && p.Y >= 0 && p.Y <= 1);

    private sealed class RibbonComparer : IEqualityComparer<StreakBackground.Ribbon>
    {
        public bool Equals(StreakBackground.Ribbon? a, StreakBackground.Ribbon? b) =>
            a is not null && b is not null && a.Color == b.Color && a.Thickness == b.Thickness && a.Points.SequenceEqual(b.Points);
        public int GetHashCode(StreakBackground.Ribbon r) => r.Color.GetHashCode();
    }
}

[Collection(MotionCollection.Name)]
public sealed class StreakDriftTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("apexrig-drift").FullName;
    public void Dispose() { MotionHelper.Policy = null; Directory.Delete(_dir, true); }

    private void MotionOn()
    {
        var s = new SettingsStore(Path.Combine(_dir, "s.json"));
        s.Update(x => x with { Animations = AnimationMode.On });
        MotionHelper.Policy = new MotionPolicy(s, () => true);
    }

    // Final review #7: the background must not redraw the window at 60 fps forever.
    [Fact]
    public void Drift_runs_at_reduced_frame_rate() => Sta.Run(() =>
    {
        MotionOn();
        var bg = new StreakBackground();
        bg.SetActive(true);
        bg.Drift.ShouldNotBeNull();
        System.Windows.Media.Animation.Timeline.GetDesiredFrameRate(bg.Drift!).ShouldBe(StreakBackground.DriftFrameRate);
        StreakBackground.DriftFrameRate.ShouldBeLessThanOrEqualTo(20);
    });

    [Fact]
    public void Inactive_window_stops_drift() => Sta.Run(() =>
    {
        MotionOn();
        var bg = new StreakBackground();
        bg.SetActive(true);
        bg.SetActive(false);
        bg.Drift.ShouldBeNull();
    });

    [Fact]
    public void Blur_sits_inside_the_cached_element() => Sta.Run(() =>
    {
        var bg = new StreakBackground();
        foreach (var host in bg.Children.OfType<Border>())
        {
            host.CacheMode.ShouldBeOfType<BitmapCache>();
            host.Effect.ShouldBeNull();
            ((FrameworkElement)host.Child).Effect.ShouldBeOfType<System.Windows.Media.Effects.BlurEffect>();
        }
        bg.Children.OfType<Border>().Count().ShouldBe(2);
    });
}

[Collection(MotionCollection.Name)]
public sealed class MotionTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("apexrig-mo").FullName;
    public void Dispose()
    {
        MotionHelper.Policy = null;
        Directory.Delete(_dir, true);
    }

    private void MotionOff()
    {
        var s = new SettingsStore(Path.Combine(_dir, "s.json"));
        s.Update(x => x with { Animations = AnimationMode.Off });
        MotionHelper.Policy = new MotionPolicy(s, () => true);
    }

    [Fact]
    public void CountUp_with_motion_off_sets_final_text_immediately() => Sta.Run(() =>
    {
        MotionOff();
        var t = new TextBlock();
        MotionHelper.CountUp(t, 1234);
        t.Text.ShouldBe(1234.ToString("N0"));
    });

    [Fact]
    public void FadeSlideIn_with_motion_off_leaves_element_fully_visible() => Sta.Run(() =>
    {
        MotionOff();
        var b = new Border { Opacity = 0 };
        MotionHelper.FadeSlideIn(b);
        b.Opacity.ShouldBe(1);
        (b.RenderTransform as TranslateTransform)?.Y.ShouldBe(0);
    });

    [Fact]
    public void GrowWidth_with_motion_off_sets_target_width() => Sta.Run(() =>
    {
        MotionOff();
        var b = new Border { Width = 0 };
        MotionHelper.GrowWidth(b, 120);
        b.Width.ShouldBe(120);
    });

    [Fact]
    public void Stagger_with_motion_off_leaves_all_visible() => Sta.Run(() =>
    {
        MotionOff();
        var items = Enumerable.Range(0, 20).Select(_ => (FrameworkElement)new Border { Opacity = 0 }).ToList();
        MotionHelper.Stagger(items);
        items.ShouldAllBe(i => i.Opacity == 1);
    });

    [Fact]
    public void Without_a_policy_motion_is_off() => Sta.Run(() =>
    {
        MotionHelper.Policy = null;
        var t = new TextBlock();
        MotionHelper.CountUp(t, 7);
        t.Text.ShouldBe("7");
    });
}
