using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace FreeKeeper.Core.Themes;

/// <summary>One theme, exactly as written in themes.json.</summary>
public sealed class ThemeDef
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Note { get; set; } = "";
    /// <summary>"classic" or "fun".</summary>
    public string Group { get; set; } = "classic";
    public bool Light { get; set; }
    /// <summary>True only for the default: use WPF's genuine Windows 7 Aero controls.</summary>
    public bool AeroControls { get; set; }
    public string Font { get; set; } = "Segoe UI";
    public double FontSize { get; set; } = 12;
    public string? LedFont { get; set; }
    public string? HeadingFont { get; set; }
    public double Radius { get; set; } = 3;
    public double? CardRadius { get; set; }
    public double FrameInset { get; set; } = 4;
    /// <summary>Button shape: flat, bevel, outline or chamfer.</summary>
    public string Button { get; set; } = "flat";
    public Dictionary<string, string> Colors { get; set; } = new();
    /// <summary>Signature touches: role → colour, gradient (v:/h:/d:), pattern:, glow:/shadow:/offset:, t: (thickness).</summary>
    public Dictionary<string, string> Roles { get; set; } = new();
}

/// <summary>Loads the theme data file and enforces WCAG contrast rules.</summary>
public static class ThemeCatalog
{
    public const string DefaultId = "aero";

    public static readonly string[] RequiredColors =
    [
        "bg", "panel", "panel2", "hover", "line", "border2", "text", "dim", "accent", "accent2", "accentSoft",
        "accentHover", "onAccent", "led", "well", "menu", "track", "track2", "danger", "dangerText", "yellow", "scroll", "scrollH",
    ];

    static readonly Lazy<List<ThemeDef>> Themes = new(Load);
    public static IReadOnlyList<ThemeDef> All => Themes.Value;

    public static ThemeDef Get(string? id) =>
        All.FirstOrDefault(t => t.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) ?? All.First(t => t.Id == DefaultId);

    static List<ThemeDef> Load()
    {
        var asm = Assembly.GetExecutingAssembly();
        var name = asm.GetManifestResourceNames().First(n => n.EndsWith("themes.json", StringComparison.OrdinalIgnoreCase));
        using var s = asm.GetManifestResourceStream(name)!;
        var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        return JsonSerializer.Deserialize<List<ThemeDef>>(s, opts) ?? [];
    }

    // ---------- Contrast (WCAG) ----------

    static readonly (string Fg, string[] On, double Min)[] Rules =
    [
        ("text", ["bg", "panel", "panel2", "menu", "well"], 4.5),
        ("dim", ["bg", "panel", "panel2"], 3.0),
        ("onAccent", ["accent"], 4.5),
        ("accent", ["panel"], 2.6),
        ("led", ["panel"], 4.5),
    ];

    /// <summary>Every rule a theme breaks (empty when all pass).</summary>
    public static List<string> Check(ThemeDef t)
    {
        var bad = new List<string>();
        foreach (var key in RequiredColors.Where(k => !t.Colors.ContainsKey(k)))
            bad.Add($"{t.Id}: missing colour '{key}'");
        foreach (var (fg, on, min) in Rules)
        {
            foreach (var b in on)
            {
                if (!t.Colors.TryGetValue(fg, out var f) || !t.Colors.TryGetValue(b, out var g)) continue;
                var c = Contrast(f, g);
                if (c < min) bad.Add($"{t.Id}: {fg} {f} on {b} {g} = {c:0.00} (< {min})");
            }
        }
        return bad;
    }

    public static double Contrast(string a, string b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    static double Luminance(string hex)
    {
        var (r, g, bl) = Rgb(hex);
        static double Lin(double c) => c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        return 0.2126 * Lin(r) + 0.7152 * Lin(g) + 0.0722 * Lin(bl);
    }

    /// <summary>#RGB, #RRGGBB or #AARRGGBB → 0..1 channels (alpha ignored).</summary>
    public static (double R, double G, double B) Rgb(string hex)
    {
        var h = hex.Trim().TrimStart('#');
        if (h.Length == 3) h = string.Concat(h.Select(c => $"{c}{c}"));
        if (h.Length == 8) h = h[2..];
        int Read(int i) => int.Parse(h.Substring(i, 2), NumberStyles.HexNumber);
        return (Read(0) / 255.0, Read(2) / 255.0, Read(4) / 255.0);
    }
}
