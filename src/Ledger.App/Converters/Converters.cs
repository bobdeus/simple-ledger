using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Ledger.App.ViewModels;

namespace Ledger.App.Converters;

/// <summary>The colour of a transaction type (or "Neutral"). Parameter "Light" gives the pale tint used behind chips.</summary>
public sealed class AccentBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var key = value?.ToString() ?? "Neutral";
        var light = string.Equals(parameter as string, "Light", StringComparison.Ordinal);
        return Application.Current.TryFindResource($"{key}{(light ? "Light" : "")}Brush") as Brush
               ?? (Brush)Application.Current.FindResource(light ? "NeutralLightBrush" : "NeutralBrush");
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>True shows, false collapses. Parameter "Invert" flips it.</summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var visible = value is true;
        if (string.Equals(parameter as string, "Invert", StringComparison.Ordinal))
        {
            visible = !visible;
        }
        return visible ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;
}

/// <summary>Collapses when the value is null, an empty string or an empty collection.</summary>
public sealed class EmptyToCollapsedConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        null => Visibility.Collapsed,
        string s when string.IsNullOrWhiteSpace(s) => Visibility.Collapsed,
        System.Collections.ICollection { Count: 0 } => Visibility.Collapsed,
        _ => Visibility.Visible,
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>A depth or indent level to a left margin.</summary>
public sealed class IndentConverter : IValueConverter
{
    public double Step { get; set; } = 24;

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        new Thickness((value is int level ? level : 0) * Step, 0, 0, 0);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>True when both values are the same object (the nav entry that is selected).</summary>
public sealed class SameItemConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture) =>
        values.Length == 2 && ReferenceEquals(values[0], values[1]);

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>True (positive) to green, false to red.</summary>
public sealed class SignBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Application.Current.FindResource(value is true ? "PositiveBrush" : "NegativeBrush");

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class SyncIndicatorBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Application.Current.FindResource(value switch
        {
            SyncIndicator.Saved => "PositiveBrush",
            SyncIndicator.Problem => "NegativeBrush",
            SyncIndicator.LocalChanges or SyncIndicator.CloudNewer => "WarningTextBrush",
            _ => "MutedTextBrush",
        });

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class SyncIndicatorGlyphConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        SyncIndicator.Saved => "",
        SyncIndicator.Problem => "",
        SyncIndicator.CloudNewer => "",
        SyncIndicator.LocalChanges => "",
        _ => "",
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>A message tone to its icon glyph, or (parameter "Brush") its colour.</summary>
public sealed class ToneConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var tone = value is MessageTone t ? t : MessageTone.Information;
        if (string.Equals(parameter as string, "Brush", StringComparison.Ordinal))
        {
            return Application.Current.FindResource(tone switch
            {
                MessageTone.Error => "NegativeBrush",
                MessageTone.Warning => "WarningTextBrush",
                MessageTone.Success => "PositiveBrush",
                _ => "PrimaryBrush",
            });
        }
        return tone switch
        {
            MessageTone.Error => "",
            MessageTone.Warning => "",
            MessageTone.Success => "",
            MessageTone.Question => "",
            _ => "",
        };
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
