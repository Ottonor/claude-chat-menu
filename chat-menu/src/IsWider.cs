using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace ChatMenu;

/// <summary>Visible only while the first width doesn't fit in the second: for the fade over long titles.</summary>
public sealed class IsWider : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values is [double text, double room] && text > room + 0.5 ? Visibility.Visible : Visibility.Hidden;

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
