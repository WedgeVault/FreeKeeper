using Microsoft.Win32;

namespace FreeKeeper.Core.Cleaning;

/// <summary>
/// winapp2.ini support: thousands of community-written cleaning rules (the format CCleaner reads).
/// Only the file parts are used — registry parts are skipped, every rule starts unticked, and FreeKeeper's
/// safety net refuses to sweep whole system or profile folders whatever a rule says.
/// </summary>
public static class WinApp2
{
    public const string DownloadUrl = "https://raw.githubusercontent.com/MoscaDotTo/Winapp2/master/Winapp2.ini";
    public const string GroupPrefix = "Community · ";

    public static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FreeKeeper", "winapp2.ini");

    static List<CleanRule>? _cache;
    static DateTime _cacheStamp;

    public static bool Installed => File.Exists(FilePath);

    /// <summary>Rules from the imported file (cached until the file changes).</summary>
    public static List<CleanRule> Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return [];
            var stamp = File.GetLastWriteTimeUtc(FilePath);
            if (_cache != null && stamp == _cacheStamp) return _cache;
            _cache = Parse(File.ReadAllText(FilePath), out _);
            _cacheStamp = stamp;
            return _cache;
        }
        catch { return []; }
    }

    /// <summary>Copies a winapp2.ini in. Returns the number of entries FreeKeeper can use.</summary>
    public static int Import(string text)
    {
        var rules = Parse(text, out int sections);
        if (sections < 5) throw new InvalidDataException("That doesn't look like a winapp2.ini file.");
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, text);
        _cache = null;
        return rules.Count;
    }

    public static async Task<int> DownloadAsync(CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(FreeKeeper.Core.Util.AppInfo.UserAgent);
        var text = await http.GetStringAsync(DownloadUrl, ct);
        return Import(text);
    }

    public static void Remove()
    {
        try { File.Delete(FilePath); } catch { }
        _cache = null;
    }

    /// <summary>Parses winapp2.ini text into cleaning rules. <paramref name="sections"/> counts every entry seen.</summary>
    public static List<CleanRule> Parse(string text, out int sections)
    {
        var rules = new List<CleanRule>();
        sections = 0;
        string? name = null;
        var keys = new List<(string Key, string Value)>();

        void Flush()
        {
            if (name != null && Build(name, keys) is { } r) rules.Add(r);
            keys.Clear();
        }

        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == ';') continue;
            if (line[0] == '[' && line[^1] == ']')
            {
                Flush();
                name = line[1..^1].Trim();
                sections++;
                continue;
            }
            int eq = line.IndexOf('=');
            if (eq > 0 && name != null) keys.Add((line[..eq].Trim(), line[(eq + 1)..].Trim()));
        }
        Flush();
        return rules.DistinctBy(r => r.Id).ToList();
    }

    static readonly Dictionary<string, string> LangSections = new()
    {
        ["3021"] = "Applications", ["3022"] = "Internet", ["3023"] = "Multimedia", ["3024"] = "Utilities",
        ["3025"] = "Windows", ["3026"] = "Firefox", ["3027"] = "Opera", ["3028"] = "Safari", ["3029"] = "Google Chrome",
        ["3030"] = "Thunderbird", ["3031"] = "Windows Store", ["3032"] = "Chromium browsers", ["3033"] = "Microsoft Edge",
    };

    static CleanRule? Build(string rawName, List<(string Key, string Value)> keys)
    {
        var name = rawName.EndsWith(" *") ? rawName[..^2].Trim() : rawName;
        string? section = null, warning = null;
        var detectReg = new List<string>();
        var detectFile = new List<string>();
        var special = new List<string>();
        var paths = new List<CleanPath>();
        var excludes = new List<CleanExclude>();

        foreach (var (key, value) in keys)
        {
            var k = key.ToLowerInvariant();
            if (k == "section") section = value;
            else if (k == "langsecref") section ??= LangSections.GetValueOrDefault(value);
            else if (k == "warning") warning = value;
            else if (k.StartsWith("detectfile")) detectFile.AddRange(Expand(value));
            else if (k.StartsWith("detectos")) { if (!OsMatches(value)) return null; }
            else if (k.StartsWith("detect")) detectReg.Add(value);
            else if (k == "specialdetect") special.Add(value);
            else if (k.StartsWith("filekey")) paths.AddRange(FileKey(value));
            else if (k.StartsWith("excludekey") && Exclude(value) is { } ex) excludes.AddRange(ex);
        }
        if (paths.Count == 0) return null; // registry-only entries aren't supported

        var group = GroupPrefix + (section ?? "Other");
        var detectPaths = detectFile.Concat(special.Select(SpecialPath).OfType<string>()).ToList();
        bool regDetected = detectReg.Count > 0 && detectReg.Any(RegKeyExists);
        if (detectReg.Count > 0 && !regDetected && detectPaths.Count == 0) detectPaths.Add(@"Z:\freekeeper\never\exists");
        if (detectReg.Count == 0 && detectPaths.Count == 0) detectPaths.AddRange(paths.Select(p => p.Path)); // show only if something is there

        return new CleanRule
        {
            Id = "wa2." + new string(name.ToLowerInvariant().Where(char.IsAsciiLetterOrDigit).ToArray()),
            Category = "Applications",
            Group = group,
            Name = name,
            DefaultOn = false,
            Warning = warning,
            Community = true,
            Paths = paths,
            Excludes = excludes,
            DetectPaths = regDetected ? [] : [.. detectPaths],
        };
    }

    /// <summary>FileKey1=%LocalAppData%\App\Cache|*.*|RECURSE  →  one CleanPath per expanded root.</summary>
    static IEnumerable<CleanPath> FileKey(string value)
    {
        var parts = value.Split('|');
        var pattern = parts.Length > 1 && parts[1].Length > 0 ? parts[1] : "*";
        pattern = string.Join('|', pattern.Split(';').Select(p => p == "*.*" ? "*" : p.Trim()).Where(p => p.Length > 0));
        bool recurse = parts.Skip(2).Any(p => p.Equals("RECURSE", StringComparison.OrdinalIgnoreCase) || p.Equals("REMOVESELF", StringComparison.OrdinalIgnoreCase));
        foreach (var root in Expand(parts[0]))
            yield return new CleanPath { Path = root, Pattern = pattern.Length == 0 ? "*" : pattern, Recurse = recurse, RemoveEmptyDirs = recurse };
    }

    /// <summary>ExcludeKey1=FILE|%AppData%\App\|keep.dat  or  PATH|%AppData%\App\Keep\</summary>
    static IEnumerable<CleanExclude>? Exclude(string value)
    {
        var parts = value.Split('|');
        if (parts.Length < 2) return null;
        var kind = parts[0].ToUpperInvariant();
        string? pattern = kind == "FILE" || (kind == "PATH" && parts.Length > 2) ? (parts.Length > 2 ? parts[2] : null) : null;
        if (kind is not ("FILE" or "PATH")) return null;
        return Expand(parts[1]).Select(p => new CleanExclude(p.TrimEnd('\\'), pattern == "*.*" ? null : pattern));
    }

    static readonly Lazy<(string Var, string[] Values)[]> Vars = new(() =>
    {
        string Sf(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        var pf = Sf(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Sf(Environment.SpecialFolder.ProgramFilesX86);
        var cpf = Sf(Environment.SpecialFolder.CommonProgramFiles);
        var cpf86 = Sf(Environment.SpecialFolder.CommonProgramFilesX86);
        var profile = Sf(Environment.SpecialFolder.UserProfile);
        return
        [
            ("%ProgramFiles%", pf86.Length > 0 && pf86 != pf ? [pf, pf86] : [pf]),
            ("%CommonProgramFiles%", cpf86.Length > 0 && cpf86 != cpf ? [cpf, cpf86] : [cpf]),
            ("%LocalLowAppData%", [Path.Combine(profile, "AppData", "LocalLow")]),
            ("%LocalAppData%", [Sf(Environment.SpecialFolder.LocalApplicationData)]),
            ("%AppData%", [Sf(Environment.SpecialFolder.ApplicationData)]),
            ("%CommonAppData%", [Sf(Environment.SpecialFolder.CommonApplicationData)]),
            ("%ProgramData%", [Sf(Environment.SpecialFolder.CommonApplicationData)]),
            ("%Documents%", [Sf(Environment.SpecialFolder.MyDocuments)]),
            ("%Pictures%", [Sf(Environment.SpecialFolder.MyPictures)]),
            ("%Music%", [Sf(Environment.SpecialFolder.MyMusic)]),
            ("%Video%", [Sf(Environment.SpecialFolder.MyVideos)]),
            ("%Desktop%", [Sf(Environment.SpecialFolder.Desktop)]),
            ("%UserProfile%", [profile]),
            ("%Public%", [Environment.GetEnvironmentVariable("PUBLIC") ?? @"C:\Users\Public"]),
            ("%WinDir%", [Sf(Environment.SpecialFolder.Windows)]),
            ("%SystemRoot%", [Sf(Environment.SpecialFolder.Windows)]),
            ("%SystemDrive%", [Path.GetPathRoot(Sf(Environment.SpecialFolder.Windows))!.TrimEnd('\\')]),
            ("%HomeDrive%", [Path.GetPathRoot(profile)!.TrimEnd('\\')]),
            ("%Tmp%", [Path.GetTempPath().TrimEnd('\\')]),
            ("%Temp%", [Path.GetTempPath().TrimEnd('\\')]),
        ];
    });

    static List<string> Expand(string path)
    {
        var results = new List<string> { path.Trim().TrimEnd('\\') };
        foreach (var (v, values) in Vars.Value)
        {
            if (!results.Any(r => r.Contains(v, StringComparison.OrdinalIgnoreCase))) continue;
            results = results.SelectMany(r => r.Contains(v, StringComparison.OrdinalIgnoreCase)
                ? values.Select(val => ReplaceIgnoreCase(r, v, val)) : [r]).ToList();
        }
        // Anything still holding an unknown %var% is dropped (PathExpander also refuses them).
        return results.Where(r => !r.Contains('%') && Path.IsPathRooted(r)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    static string ReplaceIgnoreCase(string s, string find, string with)
    {
        int i = s.IndexOf(find, StringComparison.OrdinalIgnoreCase);
        return i < 0 ? s : s[..i] + with + s[(i + find.Length)..];
    }

    static string? SpecialPath(string det) => det.ToUpperInvariant() switch
    {
        "DET_CHROME" => @"%LOCALAPPDATA%\Google\Chrome\User Data",
        "DET_MOZILLA" or "DET_FIREFOX" => @"%APPDATA%\Mozilla\Firefox",
        "DET_THUNDERBIRD" => @"%APPDATA%\Thunderbird",
        "DET_OPERA" => @"%APPDATA%\Opera Software",
        "DET_EDGE" or "DET_EDGECHROMIUM" => @"%LOCALAPPDATA%\Microsoft\Edge\User Data",
        "DET_BRAVE" => @"%LOCALAPPDATA%\BraveSoftware\Brave-Browser\User Data",
        "DET_VIVALDI" => @"%LOCALAPPDATA%\Vivaldi\User Data",
        _ => null,
    };

    static bool RegKeyExists(string path)
    {
        try
        {
            if (!Reg.RegPath.TryParse(path, out var hive, out var sub)) return false;
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var k = root.OpenSubKey(sub);
                if (k != null) return true;
            }
        }
        catch { }
        return false;
    }

    /// <summary>DetectOS=6.2| means "Windows 8 or newer", |6.1 means "up to Windows 7".</summary>
    static bool OsMatches(string value)
    {
        var parts = value.Split('|');
        var os = Environment.OSVersion.Version;
        var current = new Version(os.Major, os.Minor);
        if (parts.Length > 0 && Version.TryParse(parts[0], out var min) && current < min) return false;
        if (parts.Length > 1 && Version.TryParse(parts[1], out var max) && current > max) return false;
        return true;
    }
}
