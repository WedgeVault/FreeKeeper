using System.Text.RegularExpressions;
using FreeKeeper.Core.History;
using FreeKeeper.Core.Util;
using Microsoft.Win32;

namespace FreeKeeper.Core.Programs;

public sealed class Leftover
{
    public required string Kind { get; init; } // "Folder" or "Registry"
    public required string Path { get; init; }
    public long Size { get; set; }
    public RegistryHive Hive { get; init; }
    public RegistryView View { get; init; }
    public string? SubKey { get; init; }
}

/// <summary>Finds what an uninstaller left behind. Exact-name matches only, never protected folders.</summary>
public static partial class Leftovers
{
    static readonly HashSet<string> GenericNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Windows", "Classes", "Clients", "Policies", "RegisteredApplications", "WOW6432Node",
        "Common Files", "Intel", "ODBC", "Google", "Mozilla", "Adobe", "NVIDIA", "AMD", "Apple", "Programs",
        "Temp", "Cache", "Packages", "Update", "Updater", "Setup", "Installer", "Tools", "Games", "Steam",
    };

    public static List<Leftover> Find(InstalledProgram p, IReadOnlyList<InstalledProgram> stillInstalled)
    {
        var names = new[] { p.Name, CleanName(p.Name) }
            .Where(n => n.Length >= 4 && !GenericNames.Contains(n))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var pub = CleanPublisher(p.Publisher);
        bool usePub = pub.Length >= 3 && !GenericNames.Contains(pub) || pub.Equals("Google", StringComparison.OrdinalIgnoreCase)
                                                                     || pub.Equals("Mozilla", StringComparison.OrdinalIgnoreCase);

        var found = new List<Leftover>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Folders other installed programs still use are off-limits.
        var inUse = stillInstalled.Where(x => x != p && !string.IsNullOrEmpty(x.InstallLocation))
            .Select(x => SafePaths.Normalize(x.InstallLocation!)).ToList();

        void AddFolder(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            try
            {
                dir = SafePaths.Normalize(Environment.ExpandEnvironmentVariables(dir));
                if (!Directory.Exists(dir) || SafePaths.IsProtected(dir) || !seen.Add(dir)) return;
                if (inUse.Any(u => u.Equals(dir, StringComparison.OrdinalIgnoreCase) || SafePaths.IsUnder(u, dir))) return;
                found.Add(new Leftover { Kind = "Folder", Path = dir });
            }
            catch { }
        }

        AddFolder(p.InstallLocation);

        string Sf(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        var roots = new[]
        {
            Sf(Environment.SpecialFolder.ProgramFiles), Sf(Environment.SpecialFolder.ProgramFilesX86),
            Sf(Environment.SpecialFolder.CommonApplicationData), Sf(Environment.SpecialFolder.ApplicationData),
            Sf(Environment.SpecialFolder.LocalApplicationData),
            Path.Combine(Sf(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow"),
            Path.Combine(Sf(Environment.SpecialFolder.LocalApplicationData), "Programs"),
            Sf(Environment.SpecialFolder.Programs), Sf(Environment.SpecialFolder.CommonPrograms),
        };
        foreach (var root in roots.Where(r => r.Length > 0))
            foreach (var n in names)
            {
                AddFolder(Path.Combine(root, n));
                if (usePub) AddFolder(Path.Combine(root, pub, n));
            }

        // Registry: Software\<Name> and Software\<Publisher>\<Name>
        (RegistryHive, RegistryView)[] hives =
            [(RegistryHive.CurrentUser, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32)];
        foreach (var (hive, view) in hives)
            foreach (var n in names)
            {
                AddKey(hive, view, $@"SOFTWARE\{n}");
                if (usePub) AddKey(hive, view, $@"SOFTWARE\{pub}\{n}");
            }

        if (ProgramInventory.EntryExists(p) && p.SubKey != null)
            AddKey(p.Hive, p.View, p.SubKey);

        void AddKey(RegistryHive hive, RegistryView view, string sub)
        {
            try
            {
                using var bk = RegistryKey.OpenBaseKey(hive, view);
                using var k = bk.OpenSubKey(sub);
                if (k == null) return;
                var path = RegBackup.ToRegPath(hive, view, sub);
                if (seen.Add(path)) found.Add(new Leftover { Kind = "Registry", Path = path, Hive = hive, View = view, SubKey = sub });
            }
            catch { }
        }

        foreach (var f in found.Where(f => f.Kind == "Folder")) f.Size = FolderSize(f.Path);
        return found;
    }

    /// <summary>Folders go to the Recycle Bin; registry keys are exported to a .reg backup before deletion.</summary>
    public static (int Removed, int Failed) Remove(string programName, IEnumerable<Leftover> items)
    {
        int ok = 0, failed = 0;
        foreach (var item in items)
        {
            try
            {
                if (item.Kind == "Folder")
                {
                    if (SafePaths.IsProtected(item.Path)) { failed++; continue; }
                    if (Shell.Recycle([item.Path])) { ok++; ActionLog.Add("Programs", $"Sent leftover folder of {programName} to Recycle Bin: {item.Path}"); }
                    else failed++;
                }
                else if (item.SubKey != null)
                {
                    var backup = RegBackup.ExportKey(item.Path, $"Leftover {programName}");
                    if (backup == null) { failed++; continue; }
                    using var bk = RegistryKey.OpenBaseKey(item.Hive, item.View);
                    bk.DeleteSubKeyTree(item.SubKey, false);
                    ActionLog.Add("Programs", $"Removed leftover registry key of {programName}: {item.Path}", backup);
                    ok++;
                }
            }
            catch { failed++; }
        }
        return (ok, failed);
    }

    public static string CleanName(string name)
    {
        var n = ArchRegex().Replace(name, "");
        n = VersionRegex().Replace(n, "");
        return n.Trim(' ', '-', '_');
    }

    public static string CleanPublisher(string publisher)
    {
        var p = publisher.Trim();
        for (int i = 0; i < 2; i++) p = CompanySuffixRegex().Replace(p, "").Trim();
        return p;
    }

    static long FolderSize(string dir)
    {
        long total = 0;
        try
        {
            var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", opts)) total += f.Length;
        }
        catch { }
        return total;
    }

    [GeneratedRegex(@"\s*[\(\[]?\b(x64|x86|64-bit|32-bit|64 bit|32 bit|amd64)\b[\)\]]?", RegexOptions.IgnoreCase)]
    private static partial Regex ArchRegex();

    [GeneratedRegex(@"\s+v?\d+(\.\d+)+.*$")]
    private static partial Regex VersionRegex();

    [GeneratedRegex(@"[,.]?\s+(Inc\.?|LLC|L\.L\.C\.|Ltd\.?|Limited|Corporation|Corp\.?|GmbH|Co\.?|S\.A\.|AB|B\.V\.|Pty)$", RegexOptions.IgnoreCase)]
    private static partial Regex CompanySuffixRegex();
}
