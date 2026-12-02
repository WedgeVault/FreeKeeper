using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace FreeKeeper.App.Theme;

/// <summary>(width, height) → clip geometry with the top-left and bottom-right corners cut off (Mech Cockpit buttons).</summary>
public sealed class ChamferClipConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length < 2 || values[0] is not double w || values[1] is not double h || w <= 0 || h <= 0) return Geometry.Empty;
        double c = double.TryParse(parameter as string, NumberStyles.Float, CultureInfo.InvariantCulture, out var p) ? p : 8;
        c = Math.Min(c, Math.Min(w, h) / 2);
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(c, 0), true, true);
            ctx.LineTo(new Point(w, 0), false, false);
            ctx.LineTo(new Point(w, h - c), false, false);
            ctx.LineTo(new Point(w - c, h), false, false);
            ctx.LineTo(new Point(0, h), false, false);
            ctx.LineTo(new Point(0, c), false, false);
        }
        geo.Freeze();
        return geo;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
