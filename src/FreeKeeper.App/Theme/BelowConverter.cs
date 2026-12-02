using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace FreeKeeper.App.Theme;

/// <summary>Height of the page content → top margin, so decorative patterns start below the text (never behind it).</summary>
public sealed class BelowConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        new Thickness(0, value is double h ? h + 6 : 0, 0, 0);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
