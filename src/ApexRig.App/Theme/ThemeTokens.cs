using System.Windows.Media;

namespace ApexRig.App.Theme;

/// <summary>
/// The single source of every color in the Apex dark theme (Phase 2 spec §6.1). XAML reads these through
/// {x:Static}; tests check readability against them. Alpha values are the spec percentages × 255, rounded.
/// </summary>
public static class ThemeTokens
{
    private static Color Rgb(uint rgb, double alpha = 1) =>
        Color.FromArgb((byte)Math.Round(alpha * 255), (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    public static readonly Color BgTop = Rgb(0x0A0E27);
    public static readonly Color BgBottom = Rgb(0x120F33);

    public static readonly Color StreakViolet = Rgb(0x7C3AED, 0.55);
    public static readonly Color StreakBlue = Rgb(0x3B82F6, 0.50);
    public static readonly Color StreakMagenta = Rgb(0xC026D3, 0.35);

    public static readonly Color GlassFill = Rgb(0x1B1F3B, 0.62);
    public static readonly Color GlassFillHover = Rgb(0x232849, 0.70);
    public static readonly Color GlassBorder = Rgb(0xFFFFFF, 0.10);
    public static readonly Color GlassBorderHighlight = Rgb(0xFFFFFF, 0.18);

    public static readonly Color AccentFrom = Rgb(0x3B82F6);
    public static readonly Color AccentTo = Rgb(0x22D3EE);
    public static readonly Color OnFrom = Rgb(0x6366F1);
    public static readonly Color OnTo = Rgb(0x8B5CF6);
    public static readonly Color KnobOffFrom = Rgb(0x22D3EE);
    public static readonly Color KnobOffTo = Rgb(0x38BDF8);

    public static readonly Color TextPrimary = Rgb(0xF5F7FF);
    public static readonly Color TextSecondary = Rgb(0xA3A9C9);

    public static readonly Color TierSafe = Rgb(0x64748B);
    public static readonly Color TierAdvanced = Rgb(0xF59E0B);
    public static readonly Color TierCritical = Rgb(0xF43F5E);

    public static readonly Color Positive = Rgb(0x22C55E);
}
