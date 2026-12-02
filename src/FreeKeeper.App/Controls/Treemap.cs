using System.Collections;
using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using FreeKeeper.App.ViewModels;
using FreeKeeper.Core.Disk;
using FreeKeeper.Core.Util;

namespace FreeKeeper.App.Controls;

/// <summary>
/// Squarified treemap of a folder: each tile's area is its size. Big folder tiles show their own subfolders inside,
/// so you can see two levels at once. Click selects, double-click opens a folder.
/// </summary>
public sealed class Treemap : FrameworkElement
{
    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(nameof(ItemsSource), typeof(IEnumerable),
        typeof(Treemap), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnItemsChanged));

    public static readonly DependencyProperty SelectedItemProperty = DependencyProperty.Register(nameof(SelectedItem), typeof(DiskItem),
        typeof(Treemap), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty OpenCommandProperty = DependencyProperty.Register(nameof(OpenCommand), typeof(ICommand), typeof(Treemap));

    public IEnumerable? ItemsSource { get => (IEnumerable?)GetValue(ItemsSourceProperty); set => SetValue(ItemsSourceProperty, value); }
    public DiskItem? SelectedItem { get => (DiskItem?)GetValue(SelectedItemProperty); set => SetValue(SelectedItemProperty, value); }
    /// <summary>Executed on double-click with the DirNode to open.</summary>
    public ICommand? OpenCommand { get => (ICommand?)GetValue(OpenCommandProperty); set => SetValue(OpenCommandProperty, value); }

    static readonly Color[] Palette =
    [
        Rgb("#4F8FDA"), Rgb("#62B348"), Rgb("#EE9F38"), Rgb("#9C70D3"), Rgb("#36ADAB"),
        Rgb("#DE6257"), Rgb("#CDB43E"), Rgb("#5C7BB8"), Rgb("#C0659E"), Rgb("#7FA14A"),
    ];
    static readonly Color FilesColor = Rgb("#A9B1BD");

    readonly List<(Rect Rect, DiskItem Item)> _tiles = [];
    readonly List<(Rect Rect, DirNode Node)> _inner = [];
    Size _laidOutFor;
    DiskItem? _hover;

    public Treemap()
    {
        ClipToBounds = true;
        Focusable = true;
        FreeKeeper.App.Theme.ThemeManager.Changed += InvalidateVisual;
        System.Windows.Controls.ToolTipService.SetInitialShowDelay(this, 350);
    }

    static void OnItemsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var t = (Treemap)d;
        if (e.OldValue is INotifyCollectionChanged o) o.CollectionChanged -= t.OnCollectionChanged;
        if (e.NewValue is INotifyCollectionChanged n) n.CollectionChanged += t.OnCollectionChanged;
        t._laidOutFor = default;
    }

    void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) { _laidOutFor = default; InvalidateVisual(); }

    protected override void OnRenderSizeChanged(SizeChangedInfo info) { base.OnRenderSizeChanged(info); _laidOutFor = default; }

    // ---------- layout ----------

    void Layout()
    {
        _tiles.Clear();
        _inner.Clear();
        var size = RenderSize;
        _laidOutFor = size;
        var items = ItemsSource?.OfType<DiskItem>().Where(i => i.Size > 0).OrderByDescending(i => i.Size).ToList() ?? [];
        if (items.Count == 0 || size.Width < 4 || size.Height < 4) return;

        var area = new Rect(0, 0, size.Width, size.Height);
        Squarify(items, i => i.Size, area, (item, r) => _tiles.Add((r, item)));
    }

    static void Squarify<T>(IList<T> items, Func<T, long> weight, Rect rect, Action<T, Rect> emit)
    {
        double total = items.Sum(i => (double)weight(i));
        if (total <= 0) return;
        double scale = rect.Width * rect.Height / total;
        var areas = items.Select(i => weight(i) * scale).ToList();

        int start = 0, n = items.Count;
        while (start < n && rect.Width > 0.5 && rect.Height > 0.5)
        {
            // Leftover crumbs smaller than a couple of pixels aren't worth drawing.
            if (areas[start] < 6) break;
            double side = Math.Min(rect.Width, rect.Height);
            int end = start;
            double rowSum = 0, worst = double.MaxValue;
            while (end < n)
            {
                double s = rowSum + areas[end];
                double max = areas[start], min = areas[end];
                double w = Math.Max(side * side * max / (s * s), s * s / (side * side * min));
                if (end > start && w > worst) break;
                worst = w;
                rowSum = s;
                end++;
            }
            double thick = rowSum / side;
            if (rect.Width >= rect.Height)
            {
                double y = rect.Y;
                for (int k = start; k < end; k++)
                {
                    double h = areas[k] / thick;
                    emit(items[k], new Rect(rect.X, y, thick, h));
                    y += h;
                }
                rect = new Rect(rect.X + thick, rect.Y, Math.Max(0, rect.Width - thick), rect.Height);
            }
            else
            {
                double x = rect.X;
                for (int k = start; k < end; k++)
                {
                    double w = areas[k] / thick;
                    emit(items[k], new Rect(x, rect.Y, w, thick));
                    x += w;
                }
                rect = new Rect(rect.X, rect.Y + thick, rect.Width, Math.Max(0, rect.Height - thick));
            }
            start = end;
        }
    }

    // ---------- drawing ----------

    protected override void OnRender(DrawingContext dc)
    {
        var bg = TryFindResource("T.Bg") as Brush ?? Brushes.White;
        var text = TryFindResource("T.Text") as Brush ?? Brushes.Black;
        var font = TryFindResource("T.Font") as FontFamily ?? new FontFamily("Segoe UI");
        dc.DrawRectangle(bg, null, new Rect(RenderSize));
        if (_laidOutFor != RenderSize) Layout();
        if (_tiles.Count == 0)
        {
            var ft = Text(ItemsSource == null ? "" : "Nothing to show here.", font, 12, text);
            dc.DrawText(ft, new Point((RenderSize.Width - ft.Width) / 2, (RenderSize.Height - ft.Height) / 2));
            return;
        }
        var typeface = new Typeface(font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var bold = new Typeface(font, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var gap = new Pen(bg, 1.5);
        gap.Freeze();
        _inner.Clear();

        foreach (var (rect, item) in _tiles)
        {
            var color = item.IsFolder ? Palette[item.ColorIndex % Palette.Length] : FilesColor;
            dc.DrawRectangle(Cushion(color), gap, rect);

            bool roomForInner = item.Node is { Children.Count: > 0 } && rect.Width > 70 && rect.Height > 54;
            if (roomForInner)
            {
                // Header strip with the folder name, then its own subfolders inside.
                DrawLabel(dc, $"{item.Name}  {Format.Bytes(item.Size)}", new Rect(rect.X + 4, rect.Y + 2, rect.Width - 8, 16), bold, color, 11.5);
                var innerRect = new Rect(rect.X + 3, rect.Y + 19, Math.Max(0, rect.Width - 6), Math.Max(0, rect.Height - 22));
                var kids = item.Node!.Children.Take(60).Select(c => (Node: (DirNode?)c, Size: c.Size)).ToList();
                long rest = item.Node.Size - kids.Sum(k => k.Size);
                if (rest > 0) kids.Add((null, rest));
                kids = kids.OrderByDescending(k => k.Size).ToList();
                var light = Mix(color, Colors.White, 0.28);
                var innerPen = new Pen(new SolidColorBrush(Mix(color, Colors.Black, 0.25)), 0.8);
                Squarify(kids, k => k.Size, innerRect, (k, r) =>
                {
                    var c = k.Node == null ? Mix(color, FilesColor, 0.6) : light;
                    dc.DrawRectangle(Cushion(c), innerPen, r);
                    if (k.Node != null)
                    {
                        _inner.Add((r, k.Node));
                        if (r.Width > 46 && r.Height > 15) DrawLabel(dc, k.Node.Name, new Rect(r.X + 3, r.Y + 1, r.Width - 6, 14), typeface, c, 10.5);
                    }
                });
            }
            else if (rect.Width > 34 && rect.Height > 15)
            {
                DrawLabel(dc, item.Name, new Rect(rect.X + 4, rect.Y + 2, rect.Width - 8, 15), item.IsFolder ? bold : typeface, color, 11);
                if (rect.Height > 31)
                    DrawLabel(dc, Format.Bytes(item.Size), new Rect(rect.X + 4, rect.Y + 16, rect.Width - 8, 14), typeface, color, 10.5);
            }
        }

        var sel = SelectedItem;
        foreach (var (rect, item) in _tiles)
        {
            if (item != sel) continue;
            var accent = TryFindResource("T.Accent") as Brush ?? Brushes.DodgerBlue;
            dc.DrawRectangle(null, new Pen(Brushes.White, 3), Inflate(rect, -1.5));
            dc.DrawRectangle(null, new Pen(accent, 2), Inflate(rect, -1.5));
        }
    }

    void DrawLabel(DrawingContext dc, string s, Rect r, Typeface tf, Color tile, double size)
    {
        if (r.Width < 8 || r.Height < 8) return;
        var lum = (0.299 * tile.R + 0.587 * tile.G + 0.114 * tile.B) / 255;
        var brush = lum > 0.62 ? Brushes.Black : Brushes.White;
        var ft = new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tf, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip)
        {
            MaxTextWidth = r.Width, MaxTextHeight = r.Height, Trimming = TextTrimming.CharacterEllipsis, MaxLineCount = 1,
        };
        dc.PushClip(new RectangleGeometry(r));
        dc.DrawText(ft, r.TopLeft);
        dc.Pop();
    }

    FormattedText Text(string s, FontFamily f, double size, Brush b) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(f.Source), size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    static readonly Dictionary<Color, Brush> CushionCache = [];

    /// <summary>A soft top-lit gradient, like the glassy Windows 7 bars.</summary>
    static Brush Cushion(Color c)
    {
        if (CushionCache.TryGetValue(c, out var b)) return b;
        var g = new LinearGradientBrush(Mix(c, Colors.White, 0.22), Mix(c, Colors.Black, 0.12), 90);
        g.Freeze();
        if (CushionCache.Count < 400) CushionCache[c] = g;
        return g;
    }

    static Color Mix(Color a, Color b, double t) =>
        Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    static Color Rgb(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    static Rect Inflate(Rect r, double d) => new(r.X - d, r.Y - d, Math.Max(0, r.Width + 2 * d), Math.Max(0, r.Height + 2 * d));

    // ---------- mouse ----------

    DiskItem? TileAt(Point p) => _tiles.FirstOrDefault(t => t.Rect.Contains(p)).Item;
    DirNode? InnerAt(Point p) => _inner.FirstOrDefault(t => t.Rect.Contains(p)).Node;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        var p = e.GetPosition(this);
        if (e.ClickCount == 2)
        {
            var node = InnerAt(p) ?? TileAt(p)?.Node;
            if (node != null && OpenCommand?.CanExecute(node) == true) OpenCommand.Execute(node);
            return;
        }
        if (TileAt(p) is { } item) SelectedItem = item;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = e.GetPosition(this);
        var item = TileAt(p);
        var inner = InnerAt(p);
        var tip = inner != null ? $"{inner.FullPath}\n{Format.Bytes(inner.Size)} · {inner.TotalFiles:N0} files"
                : item != null ? $"{item.FullPath}\n{Format.Bytes(item.Size)}" + (item.IsFolder ? $" · {item.Files:N0} files" : "")
                : null;
        if (item != _hover || !Equals(ToolTip, tip))
        {
            _hover = item;
            ToolTip = tip;
        }
        Cursor = inner != null || item?.IsFolder == true ? Cursors.Hand : Cursors.Arrow;
    }
}
