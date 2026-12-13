using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Portage.App;

/// <summary>True, or a non-empty string, to Visible (or to Collapsed when <see cref="Invert"/> is set).</summary>
public sealed class VisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true or string { Length: > 0 } != Invert ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
