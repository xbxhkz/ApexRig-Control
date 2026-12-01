using System.Windows;
using System.Windows.Media;
using ApexRig.App.Theme;
using Wpf.Ui.Controls;

namespace ApexRig.App.Apply;

/// <summary>
/// Glass look for every ContentDialog. Dialogs carry warnings people must read, so the panel is nearly
/// opaque (95%) rather than see-through like cards.
/// </summary>
public static class DialogStyling
{
    private static readonly SolidColorBrush Panel = Frozen(Color.FromArgb(242, 0x1B, 0x1F, 0x3B));
    private static readonly SolidColorBrush Edge = Frozen(ThemeTokens.GlassBorderHighlight);

    public static T Apply<T>(T dialog) where T : ContentDialog
    {
        dialog.Background = Panel;
        dialog.BorderBrush = Edge;
        dialog.BorderThickness = new Thickness(1);
        dialog.Foreground = Frozen(ThemeTokens.TextPrimary);
        return dialog;
    }

    private static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
