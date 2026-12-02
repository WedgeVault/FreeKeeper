using FreeKeeper.Core.Util;
using Microsoft.Win32;

namespace FreeKeeper.Core.History;

/// <summary>Registry backups via reg.exe, so the files are plain regedit-compatible .reg files.</summary>
public static class RegBackup
{
    public static string ToRegPath(RegistryHive hive, RegistryView view, string subKey)
    {
        var root = hive switch
        {
            RegistryHive.LocalMachine => "HKLM",
            RegistryHive.CurrentUser => "HKCU",
            RegistryHive.ClassesRoot => "HKCR",
            RegistryHive.Users => "HKU",
            _ => "HKLM",
        };
        if (view == RegistryView.Registry32 && hive == RegistryHive.LocalMachine &&
            subKey.StartsWith("SOFTWARE\\", StringComparison.OrdinalIgnoreCase) &&
            !subKey.StartsWith("SOFTWARE\\WOW6432Node", StringComparison.OrdinalIgnoreCase))
            subKey = "SOFTWARE\\WOW6432Node\\" + subKey[9..];
        return $"{root}\\{subKey}";
    }

    /// <summary>Exports a key (and everything under it). Returns the backup file, or null if it failed.</summary>
    public static string? ExportKey(string regPath, string label)
    {
        try
        {
            Directory.CreateDirectory(ActionLog.BackupDir);
            var file = Path.Combine(ActionLog.BackupDir, $"{DateTime.Now:yyyyMMdd-HHmmss-fff} {Sanitize(label)}.reg");
            var r = Shell.Run(Shell.SystemTool("reg.exe"), $"export \"{regPath}\" \"{file}\" /y");
            return r.ExitCode == 0 && File.Exists(file) ? file : null;
        }
        catch { return null; }
    }

    public static bool Import(string file) =>
        Shell.Run(Shell.SystemTool("reg.exe"), $"import \"{file}\"").ExitCode == 0;

    public static string Sanitize(string label)
    {
        var bad = Path.GetInvalidFileNameChars();
        var clean = new string(label.Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim();
        return clean.Length > 60 ? clean[..60] : clean;
    }
}
