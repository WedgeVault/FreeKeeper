using System.Windows;
using System.Windows.Media;

namespace FreeKeeper.App.Theme;

/// <summary>Glossy Windows-7-style orb icons, drawn as vectors so they stay crisp at any DPI.</summary>
public static class Icons
{
    public static ImageSource Logo { get; } = Orb("#2F7FD8", "#0B3F86",
        "M24,11 L34.5,15 L34.5,23 C34.5,30 30,34.5 24,37 C18,34.5 13.5,30 13.5,23 L13.5,15 Z", fill: true,
        overlay: "M18.5,24 L22.5,28 L30,19.5", overlayColor: "#2268B8");

    public static ImageSource Home { get; } = Orb("#3C8EE6", "#11498F",
        "M24,13 L35,23 L32,23 L32,34 L27,34 L27,27.5 L21,27.5 L21,34 L16,34 L16,23 L13,23 Z", fill: true);

    public static ImageSource Cleaner { get; } = Orb("#4DB848", "#1B6B1D",
        "M31.5,11 L34,12.6 L27,24.5 L24.5,23 Z M22.2,22.2 L29.6,26.6 L25.6,36.2 C21,35.8 16.6,33.4 13.8,30.2 C17.6,29.4 20.4,26.6 22.2,22.2 Z", fill: true);

    public static ImageSource Programs { get; } = Orb("#F0A030", "#9A5300",
        "M14,18.5 L24,13.5 L34,18.5 L34,30.5 L24,35.5 L14,30.5 Z M14,18.5 L24,23.5 L34,18.5 M24,23.5 L24,35.5", fill: false);

    public static ImageSource Startup { get; } = Orb("#8A63D2", "#3E2385",
        "M18.2,17.8 A9.2,9.2 0 1,0 29.8,17.8 M24,12.5 L24,23.5", fill: false);

    public static ImageSource Processes { get; } = Orb("#20A7B0", "#0B5A60",
        "M11.5,26 L17.5,26 L20.5,17.5 L26,32.5 L29,23 L36.5,23", fill: false);

    public static ImageSource Blocker { get; } = Orb("#E0533F", "#8A1A0E",
        "M24,14.5 A9.5,9.5 0 1,1 23.99,14.5 Z M17.3,17.3 L30.7,30.7", fill: false);

    public static ImageSource History { get; } = Orb("#6B7F99", "#2C3A4F",
        "M24,14.5 A9.5,9.5 0 1,1 23.99,14.5 Z M24,18 L24,24.5 L28.5,27", fill: false);

    public static ImageSource Options { get; } = Orb("#8FA0B8", "#3A4A62",
        "M24,13.5 L24,16.5 M24,31.5 L24,34.5 M13.5,24 L16.5,24 M31.5,24 L34.5,24 M16.6,16.6 L18.7,18.7 M29.3,29.3 L31.4,31.4 " +
        "M16.6,31.4 L18.7,29.3 M29.3,18.7 L31.4,16.6 M24,19 A5,5 0 1,1 23.99,19 Z", fill: false);

    public static ImageSource Registry { get; } = Orb("#4A68DA", "#17287F",
        "M13,14 L22,14 L22,23 L13,23 Z M26,14 L35,14 L35,23 L26,23 Z M13,26 L22,26 L22,35 L13,35 Z M27.5,28.5 L35,28.5 L35,36 L27.5,36 Z", fill: true);

    public static ImageSource Services { get; } = Orb("#7E9A2E", "#384A0E",
        "M15,15.5 L25,24 L15,32.5 Z M27,16 L33,16 L33,32 L27,32 Z", fill: true);

    public static ImageSource Disk { get; } = Orb("#D4528E", "#7A1446",
        "M25.5,25 L25.5,13.5 A11.5,11.5 0 1,1 14,25 Z M22.5,22 L12,22 A10.5,10.5 0 0,1 22.5,11.5 Z", fill: true);

    public static ImageSource Duplicates { get; } = Orb("#C08A3E", "#5E3A0E",
        "M20,13 L34,13 L34,29 M14,18 L28,18 L28,35 L14,35 Z", fill: false);

    public static ImageSource Updates { get; } = Orb("#2EA8E0", "#0B4F82",
        "M24,12.5 L24,27.5 M18,22 L24,28.5 L30,22 M15,33.5 L33,33.5", fill: false);

    public static ImageSource Privacy { get; } = Orb("#3FAF8F", "#0F5A45",
        "M18.5,22 L18.5,18.5 A5.5,5.5 0 0,1 29.5,18.5 L29.5,22 M16,22 L32,22 L32,34 L16,34 Z", fill: false);

    public static ImageSource Swatter { get; } = Orb("#D9792B", "#7A3606",
        "M28.5,11.5 L37,20 L29,28 L20.5,19.5 Z M24.5,15.5 L33,24 M32.5,15.5 L24.5,23.5 M24.5,24 L13,35.5", fill: false);

    public static ImageSource Warning { get; } = Orb("#F2B630", "#9A6A00",
        "M24,14 L24,27 M24,32 L24,33.5", fill: false);

    public static ImageSource Info { get; } = Orb("#3C8EE6", "#11498F",
        "M24,15 L24,16.5 M24,21 L24,33", fill: false);

    public static ImageSource Question { get; } = Orb("#3C8EE6", "#11498F",
        "M19.5,19 C19.5,15.5 22,14 24,14 C27,14 28.8,16 28.8,18.6 C28.8,22.5 24,22.8 24,27 M24,32 L24,33.5", fill: false);

    static ImageSource Orb(string light, string dark, string glyph, bool fill, string? overlay = null, string? overlayColor = null)
    {
        var lightC = (Color)ColorConverter.ConvertFromString(light);
        var darkC = (Color)ColorConverter.ConvertFromString(dark);
        var group = new DrawingGroup();

        // Body
        var body = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.35, 0.25), Center = new Point(0.45, 0.4), RadiusX = 0.75, RadiusY = 0.75,
            GradientStops = { new GradientStop(Lighten(lightC, 0.35), 0), new GradientStop(lightC, 0.45), new GradientStop(darkC, 1) },
        };
        var rim = new Pen(new SolidColorBrush(Darken(darkC, 0.25)), 1.2);
        group.Children.Add(new GeometryDrawing(body, rim, new EllipseGeometry(new Point(24, 24), 22, 22)));

        // Bottom glow (light bouncing inside the glass)
        var glow = new RadialGradientBrush
        {
            Center = new Point(0.5, 1), GradientOrigin = new Point(0.5, 1), RadiusX = 0.6, RadiusY = 0.5,
            GradientStops = { new GradientStop(Color.FromArgb(0x90, lightC.R, lightC.G, lightC.B), 0), new GradientStop(Color.FromArgb(0, lightC.R, lightC.G, lightC.B), 1) },
        };
        group.Children.Add(new GeometryDrawing(glow, null, new EllipseGeometry(new Point(24, 33), 17, 12)));

        // Glyph
        var white = Brushes.White;
        var glyphGeo = Geometry.Parse(glyph);
        var shadowPen = new Pen(new SolidColorBrush(Color.FromArgb(0x55, 0, 0, 0)), fill ? 1.2 : 4.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        var shadowGeo = glyphGeo.Clone();
        shadowGeo.Transform = new TranslateTransform(0, 0.8);
        group.Children.Add(fill ? new GeometryDrawing(new SolidColorBrush(Color.FromArgb(0x40, 0, 0, 0)), null, shadowGeo)
                                : new GeometryDrawing(null, shadowPen, shadowGeo));
        var pen = new Pen(white, 3.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        group.Children.Add(fill ? new GeometryDrawing(white, null, glyphGeo) : new GeometryDrawing(null, pen, glyphGeo));
        if (overlay != null)
        {
            var oc = (Color)ColorConverter.ConvertFromString(overlayColor ?? dark);
            var opPen = new Pen(new SolidColorBrush(oc), 3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            group.Children.Add(new GeometryDrawing(null, opPen, Geometry.Parse(overlay)));
        }

        // Top gloss highlight
        var gloss = new LinearGradientBrush(Color.FromArgb(0xE6, 255, 255, 255), Color.FromArgb(0x10, 255, 255, 255), 90);
        group.Children.Add(new GeometryDrawing(gloss, null, new EllipseGeometry(new Point(24, 14.5), 15.5, 10)));

        group.Freeze();
        var img = new DrawingImage(group);
        img.Freeze();
        return img;
    }

    static Color Lighten(Color c, double t) =>
        Color.FromRgb((byte)(c.R + (255 - c.R) * t), (byte)(c.G + (255 - c.G) * t), (byte)(c.B + (255 - c.B) * t));

    static Color Darken(Color c, double t) =>
        Color.FromRgb((byte)(c.R * (1 - t)), (byte)(c.G * (1 - t)), (byte)(c.B * (1 - t)));
}
