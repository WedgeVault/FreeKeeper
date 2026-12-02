using System.Text.RegularExpressions;
using FreeKeeper.Core.History;
using FreeKeeper.Core.Util;
using Microsoft.Win32;

namespace FreeKeeper.Core.Reg;

public sealed record RegCheck(string Id, string Name, string Description, bool DefaultOn);

public sealed class RegIssue
{
    public required string Check { get; init; }
    public required string Problem { get; init; }
    public required string Data { get; init; }
    /// <summary>Full regedit path of the key involved.</summary>
    public required string KeyPath { get; init; }
    /// <summary>The value to remove, or null to remove the whole key.</summary>
    public string? ValueName { get; init; }
    public string Id => KeyPath + "|" + (ValueName ?? "*");
    public string Fix => ValueName == null ? "Remove key" : "Remove value";
}

/// <summary>
/// Finds registry entries that point at things which no longer exist. Deliberately conservative: an entry is only
/// reported when the path is absolute, on a drive that's connected, and definitely missing. Nothing is
/// ever reported for paths it can't be sure about (bare file names, network drives, unplugged drives).
/// Registry cleaning doesn't make Windows faster; it's tidying, so every fix is backed up first.
/// </summary>
public static class RegistryScanner
{
    public static readonly RegCheck[] Checks =
    [
        new("uninstall", "Orphaned uninstall entries", "Programs listed in Apps & Features whose files are gone", true),
        new("run", "Startup entries for missing programs", "Run keys that try to start a program that no longer exists", true),
        new("apppaths", "Broken App Paths", "Shortcuts Windows keeps for launching programs by name", true),
        new("shareddlls", "Missing shared DLLs", "Reference counts for shared files that were deleted", true),
        new("com", "ActiveX and COM classes", "Components registered to files that were deleted", true),
        new("typelib", "Type libraries", "Type information registered to files that were deleted", true),
        new("fileassoc", "File type handlers", "\"Open with\" commands for programs that are gone", true),
        new("fonts", "Missing fonts", "Font entries whose font file was deleted", true),
        new("installer", "Installer folders", "Windows Installer's list of folders that no longer exist", true),
        new("muicache", "Program name cache", "Cached names of programs that were deleted", true),
    ];

    const string HKLM = "HKEY_LOCAL_MACHINE";
    const string HKCU = "HKEY_CURRENT_USER";

    public static List<RegIssue> Scan(IReadOnlySet<string> checks, Action<string>? progress, CancellationToken ct)
    {
        var issues = new List<RegIssue>();
        void Run(string id, Action<List<RegIssue>> check)
        {
            if (!checks.Contains(id)) return;
            ct.ThrowIfCancellationRequested();
            progress?.Invoke(Checks.First(c => c.Id == id).Name);
            try { check(issues); } catch (OperationCanceledException) { throw; } catch { /* one broken area mustn't stop the scan */ }
        }

        Run("uninstall", Uninstall);
        Run("run", RunKeys);
        Run("apppaths", AppPaths);
        Run("shareddlls", SharedDlls);
        Run("com", l => Com(l, ct));
        Run("typelib", TypeLibs);
        Run("fileassoc", l => FileAssoc(l, ct));
        Run("fonts", Fonts);
        Run("installer", InstallerFolders);
        Run("muicache", MuiCache);
        return issues;
    }

    // ---------- checks ----------

    static void Uninstall(List<RegIssue> list)
    {
        foreach (var (root, sub, wow) in new[]
                 {
                     (HKLM, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", false),
                     (HKLM, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", true),
                     (HKCU, @"Software\Microsoft\Windows\CurrentVersion\Uninstall", false),
                 })
        {
            using var key = RegPath.Open($@"{root}\{sub}");
            if (key == null) continue;
            foreach (var name in RegFile.SafeSubKeyNames(key))
            {
                using var app = Sub(key, name);
                if (app == null) continue;
                if (app.GetValue("SystemComponent") is int sc && sc == 1) continue;
                var display = app.GetValue("DisplayName") as string;
                if (string.IsNullOrWhiteSpace(display)) continue;
                var uninstall = app.GetValue("UninstallString") as string ?? "";
                if (uninstall.Contains("msiexec", StringComparison.OrdinalIgnoreCase) || app.GetValue("WindowsInstaller") is int wi && wi == 1) continue;
                if (!IsMissingCommand(uninstall, wow)) continue;
                var loc = app.GetValue("InstallLocation") as string;
                if (!string.IsNullOrWhiteSpace(loc) && !IsMissingFolder(loc, wow)) continue;
                list.Add(new RegIssue
                {
                    Check = "uninstall", Problem = $"\"{display}\" is listed as installed, but its uninstaller is gone",
                    Data = CommandLine.Split(uninstall).File, KeyPath = $@"{root}\{sub}\{name}",
                });
            }
        }
    }

    static void RunKeys(List<RegIssue> list)
    {
        foreach (var (root, sub, wow) in new[]
                 {
                     (HKCU, @"Software\Microsoft\Windows\CurrentVersion\Run", false),
                     (HKCU, @"Software\Microsoft\Windows\CurrentVersion\RunOnce", false),
                     (HKLM, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", false),
                     (HKLM, @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce", false),
                     (HKLM, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", true),
                     (HKLM, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce", true),
                 })
        {
            using var key = RegPath.Open($@"{root}\{sub}");
            if (key == null) continue;
            foreach (var name in RegFile.SafeValueNames(key))
            {
                if (key.GetValue(name) is not string cmd || !IsMissingCommand(cmd, wow)) continue;
                list.Add(new RegIssue
                {
                    Check = "run", Problem = $"Startup entry \"{(name.Length == 0 ? "(Default)" : name)}\" runs a program that doesn't exist",
                    Data = cmd, KeyPath = $@"{root}\{sub}", ValueName = name,
                });
            }
        }
    }

    static void AppPaths(List<RegIssue> list)
    {
        foreach (var (root, sub, wow) in new[]
                 {
                     (HKLM, @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths", false),
                     (HKLM, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths", true),
                     (HKCU, @"Software\Microsoft\Windows\CurrentVersion\App Paths", false),
                 })
        {
            using var key = RegPath.Open($@"{root}\{sub}");
            if (key == null) continue;
            foreach (var name in RegFile.SafeSubKeyNames(key))
            {
                using var app = Sub(key, name);
                if (app?.GetValue("") is not string target || !IsMissingFile(target.Trim().Trim('"'), wow)) continue;
                list.Add(new RegIssue
                {
                    Check = "apppaths", Problem = $"\"{name}\" points to a program that doesn't exist",
                    Data = target, KeyPath = $@"{root}\{sub}\{name}",
                });
            }
        }
    }

    static void SharedDlls(List<RegIssue> list)
    {
        foreach (var (sub, wow) in new[]
                 {
                     (@"SOFTWARE\Microsoft\Windows\CurrentVersion\SharedDLLs", false),
                     (@"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\SharedDLLs", true),
                 })
        {
            using var key = RegPath.Open($@"{HKLM}\{sub}");
            if (key == null) continue;
            foreach (var name in RegFile.SafeValueNames(key))
            {
                if (!IsMissingFile(name, wow)) continue;
                list.Add(new RegIssue
                {
                    Check = "shareddlls", Problem = $"Shared file \"{Path.GetFileName(name)}\" is missing",
                    Data = name, KeyPath = $@"{HKLM}\{sub}", ValueName = name,
                });
            }
        }
    }

    static void Com(List<RegIssue> list, CancellationToken ct)
    {
        foreach (var (root, sub, wow) in new[]
                 {
                     (HKLM, @"SOFTWARE\Classes\CLSID", false),
                     (HKLM, @"SOFTWARE\Classes\WOW6432Node\CLSID", true),
                     (HKCU, @"Software\Classes\CLSID", false),
                 })
        {
            using var key = RegPath.Open($@"{root}\{sub}");
            if (key == null) continue;
            foreach (var clsid in RegFile.SafeSubKeyNames(key))
            {
                ct.ThrowIfCancellationRequested();
                using var cls = Sub(key, clsid);
                if (cls == null) continue;
                string? missing = null;
                bool anyServer = false, anyPresent = false;
                foreach (var server in new[] { "InprocServer32", "LocalServer32" })
                {
                    using var s = Sub(cls, server);
                    if (s?.GetValue("", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string path || path.Trim().Length == 0) continue;
                    anyServer = true;
                    var file = server == "LocalServer32" ? CommandLine.Split(path).File : Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
                    if (IsMissingFile(file, wow)) missing ??= file;
                    else anyPresent = true;
                }
                // Only when every registered server file is gone (one working server means the class still works).
                if (!anyServer || anyPresent || missing == null) continue;
                var name = cls.GetValue("") as string;
                list.Add(new RegIssue
                {
                    Check = "com", Problem = $"{(string.IsNullOrWhiteSpace(name) ? clsid : name)} — its file is missing",
                    Data = missing, KeyPath = $@"{root}\{sub}\{clsid}",
                });
            }
        }
    }

    static readonly Regex ResourceSuffix = new(@"\\\d+$", RegexOptions.Compiled);

    static void TypeLibs(List<RegIssue> list)
    {
        foreach (var (root, sub) in new[] { (HKLM, @"SOFTWARE\Classes\TypeLib"), (HKCU, @"Software\Classes\TypeLib") })
        {
            using var key = RegPath.Open($@"{root}\{sub}");
            if (key == null) continue;
            foreach (var guid in RegFile.SafeSubKeyNames(key))
            {
                using var lib = Sub(key, guid);
                if (lib == null) continue;
                foreach (var ver in RegFile.SafeSubKeyNames(lib))
                {
                    using var v = Sub(lib, ver);
                    if (v == null) continue;
                    string? missing = null;
                    bool anyFile = false, anyPresent = false;
                    foreach (var lcid in RegFile.SafeSubKeyNames(v))
                    {
                        using var l = Sub(v, lcid);
                        if (l == null || !int.TryParse(lcid, System.Globalization.NumberStyles.HexNumber, null, out _)) continue;
                        foreach (var plat in new[] { "win32", "win64" })
                        {
                            using var p = Sub(l, plat);
                            if (p?.GetValue("") is not string path || path.Trim().Length == 0) continue;
                            anyFile = true;
                            var file = ResourceSuffix.Replace(Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')), "");
                            if (IsMissingFile(file, plat == "win32")) missing ??= file;
                            else anyPresent = true;
                        }
                    }
                    if (!anyFile || anyPresent || missing == null) continue;
                    list.Add(new RegIssue
                    {
                        Check = "typelib", Problem = $"{v.GetValue("") as string ?? guid} (v{ver}) — its file is missing",
                        Data = missing, KeyPath = $@"{root}\{sub}\{guid}\{ver}",
                    });
                }
            }
        }
    }

    static void FileAssoc(List<RegIssue> list, CancellationToken ct)
    {
        foreach (var (root, sub) in new[] { (HKCU, @"Software\Classes"), (HKLM, @"SOFTWARE\Classes") })
        {
            using var key = RegPath.Open($@"{root}\{sub}");
            if (key == null) continue;
            foreach (var progId in RegFile.SafeSubKeyNames(key))
            {
                ct.ThrowIfCancellationRequested();
                if (progId is "CLSID" or "Interface" or "TypeLib" or "AppID" or "WOW6432Node" or "Installer" or "Local Settings") continue;
                using var prog = Sub(key, progId);
                using var shell = prog == null ? null : Sub(prog, "shell");
                if (shell == null) continue;
                foreach (var verb in RegFile.SafeSubKeyNames(shell))
                {
                    using var v = Sub(shell, verb);
                    using var cmdKey = v == null ? null : Sub(v, "command");
                    if (cmdKey == null) continue;
                    // A DelegateExecute verb is handled by a COM object, not the command line.
                    if (cmdKey.GetValue("DelegateExecute") != null) continue;
                    if (cmdKey.GetValue("") is not string cmd || !IsMissingCommand(cmd, false)) continue;
                    list.Add(new RegIssue
                    {
                        Check = "fileassoc", Problem = $"\"{verb}\" for {progId} runs a program that doesn't exist",
                        Data = cmd, KeyPath = $@"{root}\{sub}\{progId}\shell\{verb}",
                    });
                }
            }
        }
    }

    static void Fonts(List<RegIssue> list)
    {
        var sysFonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        var userFonts = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Windows\Fonts");
        foreach (var (root, dir) in new[] { (HKLM, sysFonts), (HKCU, userFonts) })
        {
            const string sub = @"Software\Microsoft\Windows NT\CurrentVersion\Fonts";
            using var key = RegPath.Open($@"{root}\{sub}");
            if (key == null) continue;
            foreach (var name in RegFile.SafeValueNames(key))
            {
                if (key.GetValue(name) is not string file || file.Trim().Length == 0) continue;
                var full = Path.IsPathRooted(file) ? Environment.ExpandEnvironmentVariables(file) : Path.Combine(dir, file);
                // A relative font name might also live in the other fonts folder.
                if (!IsMissingFile(full, false) || (!Path.IsPathRooted(file) && File.Exists(Path.Combine(root == HKLM ? userFonts : sysFonts, file)))) continue;
                list.Add(new RegIssue
                {
                    Check = "fonts", Problem = $"Font \"{name}\" — its file is missing", Data = full, KeyPath = $@"{root}\{sub}", ValueName = name,
                });
            }
        }
    }

    static void InstallerFolders(List<RegIssue> list)
    {
        const string sub = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Installer\Folders";
        using var key = RegPath.Open($@"{HKLM}\{sub}");
        if (key == null) return;
        foreach (var name in RegFile.SafeValueNames(key))
        {
            if (!IsMissingFolder(name, false)) continue;
            list.Add(new RegIssue
            {
                Check = "installer", Problem = "Installer folder no longer exists", Data = name, KeyPath = $@"{HKLM}\{sub}", ValueName = name,
            });
        }
    }

    static void MuiCache(List<RegIssue> list)
    {
        const string sub = @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache";
        using var key = RegPath.Open($@"{HKCU}\{sub}");
        if (key == null) return;
        foreach (var name in RegFile.SafeValueNames(key))
        {
            if (name.StartsWith('@') || name.Length < 4) continue;
            var dot = name.LastIndexOf('.');
            var path = dot > 0 && name[(dot + 1)..] is "FriendlyAppName" or "ApplicationCompany" ? name[..dot] : name;
            if (!IsMissingFile(path, false)) continue;
            list.Add(new RegIssue
            {
                Check = "muicache", Problem = $"Cached name for \"{Path.GetFileName(path)}\", which no longer exists",
                Data = path, KeyPath = $@"{HKCU}\{sub}", ValueName = name,
            });
        }
    }

    // ---------- "is it really gone?" ----------

    static RegistryKey? Sub(RegistryKey key, string name)
    {
        try { return key.OpenSubKey(name); } catch { return null; }
    }

    static readonly string Win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    /// <summary>True only when the path is absolute, its drive is a connected local disk, and the file isn't there.</summary>
    public static bool IsMissingFile(string path, bool wow)
    {
        if (!Certain(ref path)) return false;
        if (File.Exists(path)) return false;
        if (wow && File.Exists(To32(path))) return false;
        // 64-bit entries that name SysWOW64, or 32-bit entries that say System32, both exist on disk as the other.
        if (File.Exists(To32(path))) return false;
        return !Directory.Exists(path);
    }

    static bool IsMissingFolder(string path, bool wow)
    {
        if (!Certain(ref path)) return false;
        return !Directory.Exists(path) && !(wow && Directory.Exists(To32(path)));
    }

    static bool IsMissingCommand(string command, bool wow)
    {
        var (file, _) = CommandLine.Split(command);
        return file.Length > 0 && IsMissingFile(file, wow);
    }

    static bool Certain(ref string path)
    {
        try
        {
            path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
            if (path.Length < 4 || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\")) return false;
            if (path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || path.Contains('%')) return false;
            var root = Path.GetPathRoot(path);
            if (root == null) return false;
            var drive = new DriveInfo(root);
            return drive.IsReady && drive.DriveType == DriveType.Fixed;
        }
        catch { return false; }
    }

    static string To32(string path)
    {
        var sys32 = Path.Combine(Win, "System32");
        return path.StartsWith(sys32, StringComparison.OrdinalIgnoreCase) ? Path.Combine(Win, "SysWOW64") + path[sys32.Length..] : path;
    }

    // ---------- fixing ----------

    /// <summary>Backs everything up into one .reg file, then removes the entries. Returns (fixed, failed, backup file).</summary>
    public static (int Fixed, int Failed, string? Backup) Fix(IReadOnlyList<RegIssue> issues)
    {
        var reg = new RegFile();
        reg.Comment($"FreeKeeper registry fix backup, {DateTime.Now:g}. Double-click (or use History) to put these {issues.Count} entries back.");
        foreach (var i in issues)
        {
            if (i.ValueName == null) reg.AddKeyTree(i.KeyPath);
            else reg.AddValue(i.KeyPath, i.ValueName);
        }
        string backup;
        try { backup = reg.SaveBackup($"registry fix {issues.Count} entries"); }
        catch { return (0, issues.Count, null); } // never delete without a backup

        int ok = 0, failed = 0;
        foreach (var i in issues)
        {
            try
            {
                if (i.ValueName == null)
                {
                    if (RegPath.IsProtectedKey(i.KeyPath)) { failed++; continue; }
                    using var parent = RegPath.Open(RegPath.Parent(i.KeyPath), writable: true);
                    if (parent == null) { failed++; continue; }
                    parent.DeleteSubKeyTree(RegPath.Leaf(i.KeyPath), throwOnMissingSubKey: false);
                }
                else
                {
                    using var key = RegPath.Open(i.KeyPath, writable: true);
                    if (key == null) { failed++; continue; }
                    key.DeleteValue(i.ValueName, throwOnMissingValue: false);
                }
                ok++;
            }
            catch { failed++; }
        }
        if (ok > 0) ActionLog.Add("Registry", $"Fixed {ok} registry issue{(ok == 1 ? "" : "s")}", backup);
        return (ok, failed, backup);
    }
}
