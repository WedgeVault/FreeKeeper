using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using FreeKeeper.Core.Themes;

namespace FreeKeeper.App.Theme;

/// <summary>
/// Turns a theme from themes.json into WPF resources and swaps them in live.
/// App.Resources.MergedDictionaries: [0] control templates (Aero or themed), [1] tokens + roles, [2] FreeKeeper.xaml (role styles).
/// Everything in the UI refers to "T.*" tokens and "R.*" roles via DynamicResource, so a swap restyles every open window instantly.
/// </summary>
public static class ThemeManager
{
    static ResourceDictionary? _aero, _themed;

    public static string CurrentId { get; private set; } = ThemeCatalog.DefaultId;
    public static event Action? Changed;

    public static void Apply(string? id)
    {
        var def = ThemeCatalog.Get(id);
        var md = Application.Current.Resources.MergedDictionaries;
        _aero ??= md[0];
        _themed ??= new ResourceDictionary { Source = new Uri("/FreeKeeper;component/Theme/ThemedControls.xaml", UriKind.Relative) };

        var controls = def.AeroControls ? _aero : _themed;
        var tokens = Build(def, controls);
        if (!ReferenceEquals(md[0], controls)) md[0] = controls;
        md[1] = tokens;
        CurrentId = def.Id;
        Changed?.Invoke();
    }

    static ResourceDictionary Build(ThemeDef def, ResourceDictionary controls)
    {
        var d = new ResourceDictionary();
        var c = def.Colors;
        Brush Col(string key) => SolidBrush(c[key]);
        var transparent = Brushes.Transparent;

        foreach (var key in ThemeCatalog.RequiredColors) d["T." + Pascal(key)] = Col(key);

        d["T.Font"] = new FontFamily(def.Font);
        d["T.FontSize"] = def.FontSize;
        d["T.LedFont"] = new FontFamily(def.LedFont ?? def.Font);
        d["T.HeadingFont"] = new FontFamily(def.HeadingFont ?? def.Font);
        d["T.Radius"] = new CornerRadius(def.Radius);
        d["T.RadiusSmall"] = new CornerRadius(Math.Min(def.Radius, 4));
        d["T.RadiusTop"] = new CornerRadius(Math.Min(def.Radius, 4), Math.Min(def.Radius, 4), 0, 0);
        d["T.RadiusCard"] = new CornerRadius(def.CardRadius ?? Math.Min(def.Radius + 1, 14));
        d["T.FrameInset"] = new Thickness(def.FrameInset, 0, def.FrameInset, def.FrameInset);

        object Role(string key, object? fallback) => (def.Roles.TryGetValue(key, out var v) ? Parse(v) : fallback)!;
        void R(string key, object? fallback) => d["R." + Pascal(key)] = Role(key, fallback);

        var frame = Role("frame", Col("panel"));
        d["R.Frame"] = frame;
        R("frameInactive", Col("bg"));
        R("frameBorder", Col("border2"));
        R("frameText", Col("text"));
        R("frameOverlay", transparent);
        R("frameTitleEffect", null);
        d["R.FrameTitleWeight"] = Weight(def.Roles.GetValueOrDefault("frameTitleWeight"));
        R("clientBorder", Col("line"));

        var frameText = Role("frameText", Col("text"));
        R("cap", transparent); R("capHover", Col("hover")); R("capBorder", transparent); R("capInner", transparent);
        R("close", transparent); R("closeHover", SolidBrush("#C42B1C")); R("closeBorder", transparent);
        R("capGlyph", frameText); R("closeGlyph", frameText); R("closeHoverGlyph", Brushes.White); R("glyphEffect", null);

        R("header", Col("panel")); R("headerBorder", Col("line")); R("headerBorderThickness", new Thickness(0, 0, 0, 1));
        R("headerPattern", transparent); R("headerStrip", transparent); R("barPattern", transparent);
        R("sidebar", Col("panel")); R("sidebarBorder", Col("line"));
        R("status", Col("panel")); R("statusBorder", Col("line")); R("statusBorderThickness", new Thickness(0, 1, 0, 0)); R("statusText", Col("led"));
        R("commandBar", Col("panel")); R("commandBarBorder", Col("line")); R("commandHover", Col("hover")); R("commandHoverBorder", Col("border2"));
        R("content", Col("bg")); R("contentPattern", transparent);

        R("card", Col("panel")); R("cardBorder", Col("line")); R("cardBorderThickness", new Thickness(1)); R("cardEffect", null);
        R("heading", Col("text")); R("headingEffect", null);
        R("brand", Col("text")); R("brandEffect", null);
        d["R.BrandWeight"] = Weight(def.Roles.GetValueOrDefault("brandWeight"));
        d["R.BrandStyle"] = def.Roles.GetValueOrDefault("brandStyle") == "italic" ? FontStyles.Italic : FontStyles.Normal;
        R("link", def.Light ? Col("accent") : Col("accentHover"));

        R("selectFill", Col("accentSoft")); R("selectStroke", Col("accent")); R("selectInner", transparent); R("selectText", Col("text"));
        R("selectGlow", null); R("inactiveSelectFill", Col("hover")); R("inactiveSelectStroke", Col("border2"));
        R("hoverFill", Col("hover")); R("hoverStroke", Col("hover")); R("hoverInner", transparent); R("rowText", Col("text"));

        R("button", Col("panel2")); R("buttonText", Col("text")); R("buttonBorder", Col("border2")); R("hoverGlow", null);
        R("primary", Col("accent")); R("primaryText", Col("onAccent")); R("primaryBorder", Col("accent2")); R("primaryEffect", null);
        R("bevelLight", Col("border2")); R("bevelDark", Col("line")); R("bevelInner", transparent); R("bevelInnerDark", transparent);

        R("progress", Col("accent")); R("progressTrack", Col("track")); R("progressBorder", Col("border2")); R("progressEffect", null);
        R("drive", Col("accent")); R("driveLow", Col("danger")); R("driveTrack", Col("track")); R("driveBorder", Col("border2"));
        R("menuHighlight", Col("accentSoft")); R("menuHighlightText", Col("text"));
        R("tooltip", Col("menu")); R("tooltipText", Col("text")); R("tooltipBorder", Col("border2"));
        R("scrollTrack", transparent); R("ledEffect", null);
        R("dialogFooter", Col("panel")); R("dialogFooterBorder", Col("line")); R("searchBorder", Col("border2"));

        if (!def.AeroControls)
            d["T.ButtonTemplate"] = controls["Btn." + def.Button] ?? controls["Btn.flat"];
        return d;
    }

    // ---------- value parsing ----------

    static object? Parse(string v)
    {
        v = v.Trim();
        if (v == "none") return null;
        if (v.StartsWith("v:") || v.StartsWith("h:") || v.StartsWith("d:")) return Gradient(v);
        if (v.StartsWith("pattern:")) return Patterns.Make(v[8..]);
        if (v.StartsWith("glow:") || v.StartsWith("shadow:") || v.StartsWith("offset:")) return Effect(v);
        if (v.StartsWith("t:"))
        {
            var n = v[2..].Split(',').Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray();
            return n.Length == 4 ? new Thickness(n[0], n[1], n[2], n[3]) : new Thickness(n[0]);
        }
        return SolidBrush(v);
    }

    public static SolidColorBrush SolidBrush(string hex)
    {
        var b = new SolidColorBrush(ToColor(hex));
        b.Freeze();
        return b;
    }

    public static Color ToColor(string hex) => (Color)ColorConverter.ConvertFromString(hex.Trim());

    static Brush Gradient(string v)
    {
        var kind = v[0];
        var parts = v[2..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var g = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = kind switch { 'h' => new Point(1, 0), 'd' => new Point(1, 1), _ => new Point(0, 1) },
        };
        for (int i = 0; i < parts.Length; i++)
        {
            var bits = parts[i].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            double offset = bits.Length > 1 ? double.Parse(bits[1], CultureInfo.InvariantCulture) : parts.Length == 1 ? 0 : (double)i / (parts.Length - 1);
            g.GradientStops.Add(new GradientStop(ToColor(bits[0]), offset));
        }
        g.Freeze();
        return g;
    }

    static Effect Effect(string v)
    {
        var colon = v.IndexOf(':');
        var kind = v[..colon];
        var a = v[(colon + 1)..].Split(',', StringSplitOptions.TrimEntries);
        double N(int i, double def) => a.Length > i ? double.Parse(a[i], CultureInfo.InvariantCulture) : def;
        var e = kind switch
        {
            "glow" => new DropShadowEffect { Color = ToColor(a[0]), BlurRadius = N(1, 10), ShadowDepth = 0, Opacity = N(2, 0.8) },
            "shadow" => new DropShadowEffect { Color = ToColor(a[0]), BlurRadius = N(1, 16), ShadowDepth = N(2, 4), Direction = 270, Opacity = N(3, 0.3) },
            _ => new DropShadowEffect { Color = ToColor(a[0]), BlurRadius = 0, ShadowDepth = N(1, 3), Direction = 315, Opacity = 1 },
        };
        e.Freeze();
        return e;
    }

    static FontWeight Weight(string? v) => v == "bold" ? FontWeights.Bold : FontWeights.Normal;

    static string Pascal(string key) => char.ToUpperInvariant(key[0]) + key[1..];
}
