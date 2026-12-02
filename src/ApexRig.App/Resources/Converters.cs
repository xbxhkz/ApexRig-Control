using System.Globalization;
using System.Windows;
using System.Windows.Data;
using ApexRig.Core.Catalog;
using Wpf.Ui.Controls;

namespace ApexRig.App.Resources;

public sealed class TierToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        Application.Current.Resources[value switch
        {
            Tier.Critical => "TierCriticalBrush",
            Tier.Advanced => "TierAdvancedBrush",
            _ => "TierSafeBrush",
        }];

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class SeverityToInfoBarConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        Severity.High => InfoBarSeverity.Error,
        Severity.Medium => InfoBarSeverity.Warning,
        _ => InfoBarSeverity.Informational,
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Visible when the value is true / non-null / a non-empty string (or the opposite with parameter "invert").</summary>
public sealed class VisibleWhenConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var truthy = value switch
        {
            bool b => b,
            string s => s.Length > 0,
            int i => i != 0,
            System.Collections.ICollection c => c.Count > 0,
            null => false,
            _ => true,
        };
        if (parameter as string == "invert") truthy = !truthy;
        return truthy ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class EvidenceTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        Evidence.Measured => "Measured effect",
        Evidence.Reported => "Reported effect",
        Evidence.Disputed => "Disputed effect",
        Evidence.Cosmetic => "Cosmetic / preference",
        _ => "",
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class JoinConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is IEnumerable<string> items ? string.Join(" · ", items) : "";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}


/// <summary>Dims disabled (not applicable) cards.</summary>
public sealed class OpacityWhen : IValueConverter
{
    public static OpacityWhen Instance { get; } = new();

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is true ? 1.0 : 0.55;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>true when the value is a non-zero int (for InfoBar.IsOpen).</summary>
public sealed class BoolWhenNonZeroConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is int i && i != 0;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Tier color at 20% for tinted pill backgrounds.</summary>
public sealed class TierTintConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var c = value switch
        {
            Tier.Critical => ApexRig.App.Theme.ThemeTokens.TierCritical,
            Tier.Advanced => ApexRig.App.Theme.ThemeTokens.TierAdvanced,
            _ => ApexRig.App.Theme.ThemeTokens.TierSafe,
        };
        var b = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(51, c.R, c.G, c.B));
        b.Freeze();
        return b;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Readable tier label color: Safe uses secondary text (slate on slate is too faint); others use the tier color.</summary>
public sealed class TierTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        Application.Current.Resources[value is Tier.Safe ? "TextSecondaryBrush" : value is Tier.Critical ? "TierCriticalBrush" : "TierAdvancedBrush"];

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Fraction (0..1) × available width, for progress segment fills.</summary>
public sealed class FractionWidthConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values is [double f, double w] && !double.IsNaN(w) ? Math.Max(0, Math.Min(1, f)) * w : 0.0;

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>true when the value is a non-empty string / non-null.</summary>
public sealed class NotNullBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string s ? s.Length > 0 : value is not null;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Bright dot for applied items, faint for the rest.</summary>
public sealed class AppliedDotConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is true ? 1.0 : 0.25;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class NotConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;
}

/// <summary>0..1 → 0..100 for progress rings.</summary>
public sealed class PercentConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is double d ? d * 100 : 0.0;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Impact delta pill colors: green only for a real improvement, rose for a real regression, neutral otherwise.</summary>
public sealed class VerdictTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        Application.Current.Resources[value switch
        {
            ApexRig.Core.Impact.DeltaVerdict.Better => "PositiveBrush",
            ApexRig.Core.Impact.DeltaVerdict.Worse => "TierCriticalBrush",
            _ => "TextSecondaryBrush",
        }];
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class VerdictTintConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var c = value switch
        {
            ApexRig.Core.Impact.DeltaVerdict.Better => ApexRig.App.Theme.ThemeTokens.Positive,
            ApexRig.Core.Impact.DeltaVerdict.Worse => ApexRig.App.Theme.ThemeTokens.TierCritical,
            _ => System.Windows.Media.Colors.White,
        };
        var b = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(38, c.R, c.G, c.B));
        b.Freeze();
        return b;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
