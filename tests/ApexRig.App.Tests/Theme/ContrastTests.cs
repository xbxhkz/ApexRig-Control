using System.Windows.Media;
using ApexRig.App.Theme;

namespace ApexRig.App.Tests.Theme;

public class ContrastTests
{
    /// <summary>Glass over the brightest point of each streak (streak composited on the lighter background stop).</summary>
    public static TheoryData<string> Streaks() => ["violet", "blue", "magenta"];

    private static Color Under(string streak)
    {
        var s = streak switch { "violet" => ThemeTokens.StreakViolet, "blue" => ThemeTokens.StreakBlue, _ => ThemeTokens.StreakMagenta };
        return Contrast.Composite(ThemeTokens.GlassFill, Contrast.Composite(s, ThemeTokens.BgBottom));
    }

    [Theory]
    [MemberData(nameof(Streaks))]
    public void Primary_text_on_glass_over_brightest_streak_meets_4_5(string streak) =>
        Contrast.Ratio(ThemeTokens.TextPrimary, Under(streak)).ShouldBeGreaterThanOrEqualTo(4.5);

    [Theory]
    [MemberData(nameof(Streaks))]
    public void Secondary_text_meets_4_5(string streak) =>
        Contrast.Ratio(ThemeTokens.TextSecondary, Under(streak)).ShouldBeGreaterThanOrEqualTo(4.5);

    [Fact]
    public void Composite_of_opaque_is_identity() =>
        Contrast.Composite(Color.FromRgb(10, 20, 30), Colors.White).ShouldBe(Color.FromRgb(10, 20, 30));

    [Fact]
    public void Composite_half_white_over_black_is_mid_gray()
    {
        var c = Contrast.Composite(Color.FromArgb(128, 255, 255, 255), Colors.Black);
        c.A.ShouldBe((byte)255);
        ((int)c.R).ShouldBeInRange(127, 129);
    }

    [Fact]
    public void Ratio_black_white_is_21() => Contrast.Ratio(Colors.Black, Colors.White).ShouldBe(21, 0.01);

    [Fact]
    public void Tokens_match_spec_values()
    {
        ThemeTokens.BgTop.ShouldBe(Color.FromRgb(0x0A, 0x0E, 0x27));
        ThemeTokens.GlassFill.ShouldBe(Color.FromArgb(158, 0x1B, 0x1F, 0x3B)); // 62%
        ThemeTokens.AccentFrom.ShouldBe(Color.FromRgb(0x3B, 0x82, 0xF6));
        ThemeTokens.AccentTo.ShouldBe(Color.FromRgb(0x22, 0xD3, 0xEE));
        ThemeTokens.TierCritical.ShouldBe(Color.FromRgb(0xF4, 0x3F, 0x5E));
    }
}
