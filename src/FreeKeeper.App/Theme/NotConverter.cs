using System.Globalization;
using System.Windows.Data;

namespace FreeKeeper.App.Theme;

/// <summary>true → false and back (e.g. "disable this while scanning").</summary>
public sealed class NotConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;
}
