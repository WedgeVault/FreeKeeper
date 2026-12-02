using System.Windows;
using System.Windows.Media;

namespace FreeKeeper.App.Theme;

/// <summary>Tiled vector patterns for theme signature touches (the WPF version of BKR's inline-SVG backgrounds).</summary>
public static class Patterns
{
    /// <summary>"name" or "name:#c1,#c2".</summary>
    public static Brush Make(string spec)
    {
        var colon = spec.IndexOf(':');
        var name = colon < 0 ? spec : spec[..colon];
        var args = colon < 0 ? [] : spec[(colon + 1)..].Split(',', StringSplitOptions.TrimEntries);
        Color C(int i, string fallback) => ThemeManager.ToColor(args.Length > i ? args[i] : fallback);

        Brush b = name switch
        {
            "streaks" => Streaks(),
            "scanlines" => Scanlines(C(0, "#4CFF6A")),
            "bubbles" => Bubbles(C(0, "#BFEFFF")),
            "squiggle" => Squiggle(),
            "confetti" => Confetti(),
            "segments" => Segments(C(0, "#000080")),
            "checker" => Checker(C(0, "#C0C0C0"), C(1, "#FFFFFF")),
            "ties" => Ties(C(0, "#4A3422"), C(1, "#2C1E12")),
            "sponge" => Sponge(C(0, "#FFE14D"), C(1, "#E0BE1A")),
            _ => Brushes.Transparent,
        };
        if (b.CanFreeze) b.Freeze();
        return b;
    }

    static Brush Streaks()
    {
        var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0.35) };
        (uint argb, double o)[] stops =
        [
            (0x00FFFFFF, 0), (0x30FFFFFF, 0.18), (0x00FFFFFF, 0.2), (0x00FFFFFF, 0.42), (0x26FFFFFF, 0.47),
            (0x00FFFFFF, 0.5), (0x1CFFFFFF, 0.78), (0x00FFFFFF, 0.84),
        ];
        foreach (var (argb, o) in stops)
            g.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(argb >> 24), 255, 255, 255), o));
        return g;
    }

    static DrawingBrush Tile(Drawing drawing, double w, double h)
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, w, h))));
        group.Children.Add(drawing);
        group.ClipGeometry = new RectangleGeometry(new Rect(0, 0, w, h));
        return new DrawingBrush(group)
        {
            TileMode = TileMode.Tile, Stretch = Stretch.None,
            Viewport = new Rect(0, 0, w, h), ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, w, h), ViewboxUnits = BrushMappingMode.Absolute,
            AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top,
        };
    }

    static Color A(Color c, double alpha) => Color.FromArgb((byte)(alpha * 255), c.R, c.G, c.B);
    static SolidColorBrush S(Color c) => new(c);
    static Pen P(Color c, double w) => new(S(c), w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };

    static Brush Scanlines(Color c) =>
        Tile(new GeometryDrawing(S(A(c, 0.06)), null, new RectangleGeometry(new Rect(0, 0, 3, 1))), 3, 3);

    static Brush Bubbles(Color c)
    {
        var g = new DrawingGroup { Opacity = 0.35 };
        var pen = P(c, 2.5);
        foreach (var (x, y, r) in new (double, double, double)[] { (30, 40, 12), (52, 18, 6), (140, 120, 16), (165, 92, 7), (90, 170, 9), (180, 180, 5) })
            g.Children.Add(new GeometryDrawing(null, pen, new EllipseGeometry(new Point(x, y), r, r)));
        return Tile(g, 200, 200);
    }

    static Brush Squiggle()
    {
        var g = new DrawingGroup();
        g.Children.Add(new GeometryDrawing(null, P(ThemeManager.ToColor("#1EC8B4"), 2.5), Geometry.Parse("M0,4 q7.5,-4 15,0 t15,0 t15,0 t15,0")));
        g.Children.Add(new GeometryDrawing(null, P(ThemeManager.ToColor("#B86BFF"), 2.5), Geometry.Parse("M60,4 q7.5,4 15,0 t15,0 t15,0 t15,0")));
        g.Children.Add(new GeometryDrawing(S(ThemeManager.ToColor("#FFD23F")), null, new EllipseGeometry(new Point(58, 4), 2, 2)));
        g.Children.Add(new GeometryDrawing(S(ThemeManager.ToColor("#FF4FA3")), null, new EllipseGeometry(new Point(118, 4), 2, 2)));
        return Tile(g, 120, 8);
    }

    static Brush Confetti()
    {
        var g = new DrawingGroup { Opacity = 0.22 };
        g.Children.Add(new GeometryDrawing(null, P(ThemeManager.ToColor("#1EC8B4"), 5), Geometry.Parse("M20,40 q14,-16 28,0 t28,0")));
        g.Children.Add(new GeometryDrawing(null, P(ThemeManager.ToColor("#B86BFF"), 6), Geometry.Parse("M130,160 C150,130 180,190 205,150")));
        g.Children.Add(new GeometryDrawing(null, P(ThemeManager.ToColor("#FFD23F"), 4), Geometry.Parse("M150,30 l18,18 M168,30 l-18,18")));
        g.Children.Add(new GeometryDrawing(null, P(ThemeManager.ToColor("#FF4FA3"), 4), Geometry.Parse("M40,170 l14,-24 l14,24z")));
        g.Children.Add(new GeometryDrawing(null, P(ThemeManager.ToColor("#1EC8B4"), 4), new EllipseGeometry(new Point(100, 95), 6, 6)));
        return Tile(g, 220, 220);
    }

    static Brush Segments(Color c) =>
        Tile(new GeometryDrawing(S(c), null, new RectangleGeometry(new Rect(0, 0, 8, 200))), 10, 200);

    static Brush Checker(Color a, Color b)
    {
        var g = new DrawingGroup();
        g.Children.Add(new GeometryDrawing(S(a), null, new RectangleGeometry(new Rect(0, 0, 2, 2))));
        g.Children.Add(new GeometryDrawing(S(b), null, new RectangleGeometry(new Rect(0, 0, 1, 1))));
        g.Children.Add(new GeometryDrawing(S(b), null, new RectangleGeometry(new Rect(1, 1, 1, 1))));
        return Tile(g, 2, 2);
    }

    static Brush Ties(Color a, Color b)
    {
        var g = new DrawingGroup();
        g.Children.Add(new GeometryDrawing(S(b), null, new RectangleGeometry(new Rect(0, 0, 11, 200))));
        g.Children.Add(new GeometryDrawing(S(a), null, new RectangleGeometry(new Rect(0, 0, 5, 200))));
        return Tile(g, 11, 200);
    }

    static Brush Sponge(Color face, Color hole)
    {
        var g = new DrawingGroup();
        g.Children.Add(new GeometryDrawing(S(face), null, new RectangleGeometry(new Rect(0, 0, 46, 30))));
        foreach (var (x, y, r) in new (double, double, double)[] { (10, 9, 3.5), (31, 20, 4.5), (38, 6, 2.5), (18, 24, 2), (25, 4, 1.8) })
            g.Children.Add(new GeometryDrawing(S(hole), null, new EllipseGeometry(new Point(x, y), r, r)));
        return Tile(g, 46, 30);
    }
}
