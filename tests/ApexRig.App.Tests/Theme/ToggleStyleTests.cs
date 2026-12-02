using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;
using Wpf.Ui.Controls;

namespace ApexRig.App.Tests.Theme;

[Collection(ApexRig.App.Tests.Motion.MotionCollection.Name)]
public class ToggleStyleTests
{
    private static ResourceDictionary ThemeResources()
    {
        _ = Application.Current; // Application's static constructor registers the pack:// scheme
        var rd = new ResourceDictionary();
        foreach (var f in new[] { "Tokens", "Glass", "Toggle" })
            rd.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"pack://application:,,,/ApexRig-Control;component/Theme/{f}.xaml") });
        return rd;
    }

    private static ToggleSwitch Make(bool isChecked = false, bool enabled = true)
    {
        var res = ThemeResources();
        var t = new ToggleSwitch { Style = (Style)res[typeof(ToggleSwitch)], IsEnabled = enabled };
        t.Resources.MergedDictionaries.Add(res);
        t.ApplyTemplate();
        t.IsChecked = isChecked;
        return t;
    }

    [Fact]
    public void ToggleSwitch_uses_apex_template() => Sta.Run(() =>
    {
        var t = Make();
        t.Template.FindName("PART_Knob", t).ShouldBeOfType<Ellipse>();
        ((FrameworkElement)t.Template.FindName("PART_Track", t)).Width.ShouldBe(64);
    });

    [Fact]
    public void Checked_with_motion_off_places_knob_at_34() => Sta.Run(() =>
    {
        ApexRig.App.Motion.Motion.Policy = null;
        var t = Make(isChecked: true);
        var host = (FrameworkElement)t.Template.FindName("PART_KnobHost", t);
        ((TranslateTransform)host.RenderTransform).X.ShouldBe(34);
        t.IsChecked = false;
        ((TranslateTransform)host.RenderTransform).X.ShouldBe(0);
    });

    [Fact]
    public void Checked_shows_on_gradient_layer() => Sta.Run(() =>
    {
        var t = Make(isChecked: true);
        ((UIElement)t.Template.FindName("PART_KnobOn", t)).Opacity.ShouldBe(1);
    });

    [Fact]
    public void Disabled_toggle_has_no_glow() => Sta.Run(() =>
    {
        var t = Make(isChecked: true, enabled: false);
        ((UIElement)t.Template.FindName("PART_KnobHost", t)).Effect.ShouldBeNull();
        t.Opacity.ShouldBe(0.4, 0.001);
    });

    [Fact]
    public void Enabled_checked_toggle_glows() => Sta.Run(() =>
    {
        var t = Make(isChecked: true);
        ((UIElement)t.Template.FindName("PART_KnobHost", t)).Effect.ShouldNotBeNull();
    });
}
