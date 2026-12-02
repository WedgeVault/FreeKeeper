namespace FreeKeeper.Core.Cleaning;

public readonly record struct CleanMeasure(long Bytes, int Files);

/// <summary>One folder to sweep. Path may contain %ENV% vars and '*' wildcard folder segments.</summary>
public sealed class CleanPath
{
    public required string Path { get; init; }
    /// <summary>File name pattern(s), '|' separated. "*" = everything.</summary>
    public string Pattern { get; init; } = "*";
    public bool Recurse { get; init; } = true;
    /// <summary>Skip files modified more recently than this.</summary>
    public int MinAgeHours { get; init; }
    public bool RemoveEmptyDirs { get; init; } = true;
}

/// <summary>Files a rule must leave alone: everything under Dir, or only names matching Pattern there.</summary>
public sealed record CleanExclude(string Dir, string? Pattern);

public sealed class CleanRule
{
    public required string Id { get; init; }
    /// <summary>"System", "Browsers" or "Applications" — the tab it lives on.</summary>
    public required string Category { get; init; }
    public required string Group { get; init; }
    public required string Name { get; init; }
    public bool DefaultOn { get; init; } = true;
    public string? Warning { get; init; }
    /// <summary>Process names (no .exe) that must be closed for this rule to clean properly.</summary>
    public string[] Processes { get; init; } = [];
    public List<CleanPath> Paths { get; init; } = [];
    /// <summary>Rule only shows when one of these exists (app is installed). Empty = always show.</summary>
    public string[] DetectPaths { get; init; } = [];
    /// <summary>Folders/files inside the rule's paths to skip (winapp2 ExcludeKey).</summary>
    public List<CleanExclude> Excludes { get; init; } = [];
    /// <summary>Imported community rule (winapp2.ini): extra safety checks apply.</summary>
    public bool Community { get; init; }

    /// <summary>Custom measure/clean for things that aren't plain folders (Recycle Bin).</summary>
    public Func<CleanMeasure>? MeasureSpecial { get; init; }
    public Func<CleanMeasure>? CleanSpecial { get; init; }

    public bool IsDetected() =>
        DetectPaths.Length == 0 ||
        DetectPaths.Any(p => PathExpander.Expand(p).Any(x => Directory.Exists(x) || File.Exists(x)));
}

public static class PathExpander
{
    /// <summary>Expands env vars and wildcard folder segments into concrete paths.</summary>
    public static List<string> Expand(string path)
    {
        path = Environment.ExpandEnvironmentVariables(path);
        if (path.Contains('%')) return [];
        if (path.IndexOfAny(['*', '?']) < 0) return [path];

        var parts = path.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var current = new List<string> { parts[0] + "\\" };
        for (int i = 1; i < parts.Length; i++)
        {
            var seg = parts[i];
            var next = new List<string>();
            foreach (var c in current)
            {
                if (seg.IndexOfAny(['*', '?']) >= 0)
                {
                    try { if (Directory.Exists(c)) next.AddRange(Directory.EnumerateDirectories(c, seg)); }
                    catch { /* unreadable */ }
                }
                else next.Add(System.IO.Path.Combine(c, seg));
            }
            current = next;
            if (current.Count == 0) break;
        }
        return current;
    }
}
