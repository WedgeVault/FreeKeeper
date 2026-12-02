using Microsoft.Win32;

namespace FreeKeeper.Core.Reg;

/// <summary>A registry location written the regedit way: "HKEY_LOCAL_MACHINE\SOFTWARE\Foo".</summary>
public static class RegPath
{
    public static readonly (string Name, string Short, RegistryHive Hive)[] Hives =
    [
        ("HKEY_CLASSES_ROOT", "HKCR", RegistryHive.ClassesRoot),
        ("HKEY_CURRENT_USER", "HKCU", RegistryHive.CurrentUser),
        ("HKEY_LOCAL_MACHINE", "HKLM", RegistryHive.LocalMachine),
        ("HKEY_USERS", "HKU", RegistryHive.Users),
        ("HKEY_CURRENT_CONFIG", "HKCC", RegistryHive.CurrentConfig),
    ];

    public static string HiveName(RegistryHive hive) => Hives.First(h => h.Hive == hive).Name;

    /// <summary>Splits "HKLM\Software\X" or "HKEY_LOCAL_MACHINE\Software\X" (also "Computer\…" from regedit's address bar).</summary>
    public static bool TryParse(string path, out RegistryHive hive, out string subKey)
    {
        hive = RegistryHive.LocalMachine;
        subKey = "";
        var p = path.Trim().Trim('\\');
        if (p.StartsWith("Computer\\", StringComparison.OrdinalIgnoreCase)) p = p[9..];
        var slash = p.IndexOf('\\');
        var root = slash < 0 ? p : p[..slash];
        foreach (var h in Hives)
        {
            if (root.Equals(h.Name, StringComparison.OrdinalIgnoreCase) || root.Equals(h.Short, StringComparison.OrdinalIgnoreCase))
            {
                hive = h.Hive;
                subKey = slash < 0 ? "" : p[(slash + 1)..].Trim('\\');
                return true;
            }
        }
        return false;
    }

    public static string Combine(RegistryHive hive, string subKey) =>
        subKey.Length == 0 ? HiveName(hive) : HiveName(hive) + "\\" + subKey;

    /// <summary>Opens a key in the 64-bit view (where WOW6432Node is visible as a normal subkey).</summary>
    public static RegistryKey? Open(string fullPath, bool writable = false)
    {
        if (!TryParse(fullPath, out var hive, out var sub)) return null;
        var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        if (sub.Length == 0) return root;
        try { return root.OpenSubKey(sub, writable); }
        catch { return null; }
        finally { if (sub.Length != 0) root.Dispose(); }
    }

    public static string Parent(string fullPath)
    {
        var i = fullPath.TrimEnd('\\').LastIndexOf('\\');
        return i < 0 ? "" : fullPath[..i];
    }

    public static string Leaf(string fullPath)
    {
        var i = fullPath.TrimEnd('\\').LastIndexOf('\\');
        return i < 0 ? fullPath : fullPath[(i + 1)..];
    }

    public static int Depth(string fullPath) => fullPath.Trim('\\').Count(c => c == '\\');

    /// <summary>Keys that must never be deleted or renamed: hive roots, their first two levels, and the security hives.</summary>
    public static bool IsProtectedKey(string fullPath)
    {
        if (!TryParse(fullPath, out var hive, out var sub)) return true;
        if (sub.Length == 0) return true;
        int depth = sub.Count(c => c == '\\');
        if (depth < 1) return true; // e.g. HKLM\SOFTWARE, HKCU\Software
        if (hive == RegistryHive.LocalMachine &&
            (sub.StartsWith("SAM", StringComparison.OrdinalIgnoreCase) || sub.StartsWith("SECURITY", StringComparison.OrdinalIgnoreCase) ||
             sub.StartsWith("SYSTEM\\CurrentControlSet\\Control", StringComparison.OrdinalIgnoreCase) && depth < 4 ||
             sub.Equals("SYSTEM\\CurrentControlSet\\Services", StringComparison.OrdinalIgnoreCase) ||
             sub.Equals("SYSTEM\\CurrentControlSet", StringComparison.OrdinalIgnoreCase) ||
             sub.Equals("SOFTWARE\\Microsoft\\Windows", StringComparison.OrdinalIgnoreCase) ||
             sub.Equals("SOFTWARE\\Microsoft\\Windows NT", StringComparison.OrdinalIgnoreCase) ||
             sub.Equals("SOFTWARE\\Microsoft\\Windows\\CurrentVersion", StringComparison.OrdinalIgnoreCase) ||
             sub.Equals("SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion", StringComparison.OrdinalIgnoreCase)))
            return true;
        return false;
    }
}
