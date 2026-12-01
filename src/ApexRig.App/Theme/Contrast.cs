using System.Windows.Media;

namespace ApexRig.App.Theme;

/// <summary>Color math used to prove text stays readable on glass (WCAG 2.x contrast ratio).</summary>
public static class Contrast
{
    /// <summary>Alpha "over" compositing of a (possibly translucent) color onto an opaque background.</summary>
    public static Color Composite(Color over, Color under)
    {
        var a = over.A / 255.0;
        byte Mix(byte f, byte b) => (byte)Math.Round(f * a + b * (1 - a));
        return Color.FromRgb(Mix(over.R, under.R), Mix(over.G, under.G), Mix(over.B, under.B));
    }

    public static double Ratio(Color a, Color b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(Color c)
    {
        static double Channel(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }
}
