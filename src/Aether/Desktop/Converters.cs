using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Aether.Desktop;

/// <summary>
/// Shows element when bound string length is 0 (placeholder text).
/// </summary>
public sealed class ZeroToVisibleConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is int len) return len == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (value is string s) return string.IsNullOrEmpty(s) ? Visibility.Visible : Visibility.Collapsed;
        return Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
