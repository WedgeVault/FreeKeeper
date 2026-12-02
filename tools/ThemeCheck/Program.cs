// Contrast check for every theme in src/FreeKeeper.Core/Themes/themes.json (WCAG text and control contrast).
// Exit code 1 if any theme fails, so build.ps1 stops.
using FreeKeeper.Core.Themes;

var all = ThemeCatalog.All;
var bad = new List<string>();
var ids = new HashSet<string>();
foreach (var t in all)
{
    if (!ids.Add(t.Id)) bad.Add($"{t.Id}: duplicate id");
    bad.AddRange(ThemeCatalog.Check(t));
    var c = t.Colors;
    string Cr(string a, string b) => c.ContainsKey(a) && c.ContainsKey(b) ? ThemeCatalog.Contrast(c[a], c[b]).ToString("0.0") : "-";
    Console.WriteLine($"{t.Id,-10} text/bg {Cr("text", "bg"),5}  dim/panel {Cr("dim", "panel"),5}  on-accent {Cr("onAccent", "accent"),5}  accent/panel {Cr("accent", "panel"),5}  led/panel {Cr("led", "panel"),5}");
}
if (all.Count == 0 || all[0].Id != ThemeCatalog.DefaultId) bad.Add($"the default theme '{ThemeCatalog.DefaultId}' must come first");

Console.WriteLine();
Console.WriteLine(bad.Count == 0 ? $"All {all.Count} themes pass the contrast checks." : string.Join(Environment.NewLine, bad));
return bad.Count == 0 ? 0 : 1;
