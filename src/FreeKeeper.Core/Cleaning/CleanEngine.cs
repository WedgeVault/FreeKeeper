using System.Diagnostics;
using System.IO.Enumeration;
using FreeKeeper.Core.Util;

namespace FreeKeeper.Core.Cleaning;

public sealed class RuleResult
{
    public required CleanRule Rule { get; init; }
    public long Bytes;
    public int Files;
    public int Skipped;
}

public readonly record struct CleanProgress(string Current, int Done, int Total);

public static class CleanEngine
{
    public static Task<List<RuleResult>> AnalyzeAsync(IReadOnlyList<CleanRule> rules, IProgress<CleanProgress>? progress, CancellationToken ct) =>
        Task.Run(() => RunAll(rules, delete: false, progress, ct), ct);

    public static Task<List<RuleResult>> CleanAsync(IReadOnlyList<CleanRule> rules, IProgress<CleanProgress>? progress, CancellationToken ct) =>
        Task.Run(() => RunAll(rules, delete: true, progress, ct), ct);

    /// <summary>Friendly app name → running process names, for rules whose app is open right now.</summary>
    public static Dictionary<string, string[]> RunningApps(IEnumerable<CleanRule> rules)
    {
        var result = new Dictionary<string, string[]>();
        foreach (var g in rules.Where(r => r.Processes.Length > 0).GroupBy(r => r.Group))
        {
            var procs = g.SelectMany(r => r.Processes).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (procs.Any(IsRunning)) result[g.Key] = procs;
        }
        return result;
    }

    static bool IsRunning(string name)
    {
        var ps = Process.GetProcessesByName(name);
        foreach (var p in ps) p.Dispose();
        return ps.Length > 0;
    }

    /// <summary>Politely closes apps (like clicking X), then force-closes anything still open after a few seconds.</summary>
    public static async Task CloseAppsAsync(IEnumerable<string> processNames)
    {
        var names = processNames.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var n in names)
            foreach (var p in Process.GetProcessesByName(n))
                using (p) { try { p.CloseMainWindow(); } catch { } }

        for (int i = 0; i < 12 && names.Any(IsRunning); i++) await Task.Delay(500);

        foreach (var n in names)
            foreach (var p in Process.GetProcessesByName(n))
                using (p) { try { p.Kill(true); } catch { } }
        await Task.Delay(400);
    }

    static List<RuleResult> RunAll(IReadOnlyList<CleanRule> rules, bool delete, IProgress<CleanProgress>? progress, CancellationToken ct)
    {
        var results = new RuleResult[rules.Count];
        int done = 0;
        Parallel.For(0, rules.Count, new ParallelOptions { MaxDegreeOfParallelism = delete ? 2 : 4, CancellationToken = ct }, i =>
        {
            var rule = rules[i];
            progress?.Report(new CleanProgress($"{rule.Group} – {rule.Name}", Volatile.Read(ref done), rules.Count));
            results[i] = RunRule(rule, delete, ct);
            Interlocked.Increment(ref done);
        });
        progress?.Report(new CleanProgress("", rules.Count, rules.Count));
        return [.. results];
    }

    static RuleResult RunRule(CleanRule rule, bool delete, CancellationToken ct)
    {
        var r = new RuleResult { Rule = rule };
        if (rule.MeasureSpecial != null)
        {
            try
            {
                var m = delete && rule.CleanSpecial != null ? rule.CleanSpecial() : rule.MeasureSpecial();
                r.Bytes = m.Bytes; r.Files = m.Files;
            }
            catch { r.Skipped++; }
            return r;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var cp in rule.Paths)
        {
            foreach (var dir in PathExpander.Expand(cp.Path))
            {
                ct.ThrowIfCancellationRequested();
                if (!seen.Add(dir + "|" + cp.Pattern) || !Directory.Exists(dir)) continue;
                // Community rules never get to sweep a whole system/profile folder, whatever they say.
                if (rule.Community && (cp.Recurse || cp.Pattern == "*") && SafePaths.IsProtected(dir)) { r.Skipped++; continue; }
                Sweep(dir, cp, rule.Excludes, delete, r, ct);
                if (delete && cp.Recurse && cp.RemoveEmptyDirs) RemoveEmptyDirs(dir);
            }
        }
        return r;
    }

    readonly record struct Hit(string Path, long Length, DateTime LastWriteUtc, FileAttributes Attributes);

    static void Sweep(string dir, CleanPath cp, List<CleanExclude> excludes, bool delete, RuleResult r, CancellationToken ct)
    {
        var patterns = cp.Pattern == "*" ? null : cp.Pattern.Split('|');
        var cutoff = cp.MinAgeHours > 0 ? DateTime.UtcNow.AddHours(-cp.MinAgeHours) : DateTime.MaxValue;
        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = cp.Recurse,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint, // never follow junctions/symlinks out of the folder
            ReturnSpecialDirectories = false,
        };

        var files = new FileSystemEnumerable<Hit>(dir,
            (ref FileSystemEntry e) => new Hit(e.ToFullPath(), e.Length, e.LastWriteTimeUtc.UtcDateTime, e.Attributes), opts)
        {
            ShouldIncludePredicate = (ref FileSystemEntry e) =>
            {
                if (e.IsDirectory) return false;
                if (patterns == null) return true;
                foreach (var p in patterns)
                    if (FileSystemName.MatchesSimpleExpression(p, e.FileName)) return true;
                return false;
            },
        };

        try
        {
            foreach (var f in files)
            {
                ct.ThrowIfCancellationRequested();
                if (f.LastWriteUtc > cutoff) continue;
                if (excludes.Count > 0 && IsExcluded(f.Path, excludes)) continue;
                if (!delete) { r.Bytes += f.Length; r.Files++; continue; }
                try
                {
                    if ((f.Attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(f.Path, FileAttributes.Normal);
                    File.Delete(f.Path);
                    r.Bytes += f.Length; r.Files++;
                }
                catch { r.Skipped++; } // in use or protected — leave it
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { r.Skipped++; }
    }

    static bool IsExcluded(string path, List<CleanExclude> excludes)
    {
        foreach (var x in excludes)
        {
            if (!path.StartsWith(x.Dir + "\\", StringComparison.OrdinalIgnoreCase)) continue;
            if (x.Pattern == null) return true;
            if (x.Pattern.Split(';').Any(p => FileSystemName.MatchesSimpleExpression(p.Trim(), Path.GetFileName(path)))) return true;
        }
        return false;
    }

    static void RemoveEmptyDirs(string root)
    {
        try
        {
            var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var d in Directory.EnumerateDirectories(root, "*", opts).OrderByDescending(d => d.Length).ToList())
            {
                try { Directory.Delete(d, recursive: false); } catch { }
            }
        }
        catch { }
    }
}
