using FreeKeeper.Core.History;
using Microsoft.Win32;

namespace FreeKeeper.Core.Blocking;

/// <summary>
/// Stops an exe from launching via Image File Execution Options: Windows starts our "--blocked"
/// notice instead of the program. Matching is by file name, as Windows does it.
/// </summary>
public static class LaunchBlocker
{
    const string Ifeo = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";
    const string Marker = "KeeperBlocked";
    const string PrevDebugger = "KeeperPreviousDebugger";
    const string SwatterMarker = "KeeperSwatter";
    static readonly RegistryView[] Views = [RegistryView.Registry64, RegistryView.Registry32];

    /// <summary>Set at startup to "\"...\FreeKeeper.exe\" --blocked".</summary>
    public static string? DebuggerCommand { get; set; }

    /// <summary>Blocking these would break Windows or FreeKeeper itself.</summary>
    public static readonly HashSet<string> NeverBlock = new(StringComparer.OrdinalIgnoreCase)
    {
        "freekeeper.exe", "explorer.exe", "csrss.exe", "winlogon.exe", "lsass.exe", "services.exe", "svchost.exe", "smss.exe",
        "wininit.exe", "dwm.exe", "userinit.exe", "sihost.exe", "taskmgr.exe", "conhost.exe", "ctfmon.exe", "fontdrvhost.exe",
        "logonui.exe", "consent.exe", "dllhost.exe", "rundll32.exe", "msiexec.exe", "powershell.exe", "reg.exe", "regedit.exe",
        "schtasks.exe", "cmd.exe", "searchhost.exe", "startmenuexperiencehost.exe", "runtimebroker.exe", "shellexperiencehost.exe",
    };

    /// <summary>swatter: blocked by the Slop Swatter, so the launch notice offers "Allow it this time?".</summary>
    public static void Block(string exeName, bool swatter = false, bool log = true)
    {
        exeName = Path.GetFileName(exeName);
        if (DebuggerCommand == null) throw new InvalidOperationException("Blocker isn't ready.");
        if (NeverBlock.Contains(exeName)) throw new InvalidOperationException($"Blocking {exeName} would break Windows or FreeKeeper, so it isn't allowed.");

        foreach (var view in Views)
        {
            using var bk = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var k = bk.CreateSubKey($@"{Ifeo}\{exeName}", writable: true);
            if (k.GetValue(Marker) == null && k.GetValue("Debugger") is string existing)
                k.SetValue(PrevDebugger, existing);
            k.SetValue("Debugger", DebuggerCommand);
            k.SetValue(Marker, 1, RegistryValueKind.DWord);
            if (swatter) k.SetValue(SwatterMarker, 1, RegistryValueKind.DWord);
        }
        if (log) ActionLog.Add(swatter ? "Slop Swatter" : "Blocker", $"Blocked {exeName} from running");
    }

    public static void Unblock(string exeName, bool log = true)
    {
        foreach (var view in Views)
        {
            using var bk = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using (var k = bk.OpenSubKey($@"{Ifeo}\{exeName}", writable: true))
            {
                if (k?.GetValue(Marker) == null) continue;
                if (k.GetValue(PrevDebugger) is string prev) k.SetValue("Debugger", prev);
                else k.DeleteValue("Debugger", false);
                k.DeleteValue(PrevDebugger, false);
                k.DeleteValue(Marker, false);
                k.DeleteValue(SwatterMarker, false);
                if (k.ValueCount > 0 || k.SubKeyCount > 0) continue;
            }
            bk.DeleteSubKey($@"{Ifeo}\{exeName}", false);
        }
        if (log) ActionLog.Add("Blocker", $"Unblocked {exeName}");
    }

    /// <summary>
    /// Points existing blocks at <paramref name="debuggerCommand"/> when the program they launch is gone or is the app under
    /// its earlier name (Keeper.exe) — so blocks keep working after an update or a move. Returns how many programs changed.
    /// </summary>
    public static int Repoint(string debuggerCommand)
    {
        var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var view in Views)
        {
            using var bk = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var root = bk.OpenSubKey(Ifeo);
            if (root == null) continue;
            foreach (var name in root.GetSubKeyNames())
            {
                try
                {
                    using var k = root.OpenSubKey(name);
                    if (k?.GetValue(Marker) == null || k.GetValue("Debugger") is not string current) continue;
                    if (current.Equals(debuggerCommand, StringComparison.OrdinalIgnoreCase)) continue;
                    var exe = Util.CommandLine.Split(current).File.Trim('"');
                    if (File.Exists(exe) && !Path.GetFileName(exe).Equals("Keeper.exe", StringComparison.OrdinalIgnoreCase)) continue;
                    using var w = root.OpenSubKey(name, writable: true);
                    w!.SetValue("Debugger", debuggerCommand);
                    changed.Add(name);
                }
                catch { }
            }
        }
        return changed.Count;
    }

    public static List<string> List()
    {
        var result = new List<string>();
        using var bk = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var root = bk.OpenSubKey(Ifeo);
        if (root == null) return result;
        foreach (var name in root.GetSubKeyNames())
        {
            try
            {
                using var k = root.OpenSubKey(name);
                if (k?.GetValue(Marker) != null) result.Add(name);
            }
            catch { }
        }
        result.Sort(StringComparer.OrdinalIgnoreCase);
        return result;
    }

    /// <summary>Blocked by the Slop Swatter (readable without admin, so the launch notice can check).</summary>
    public static bool IsSwatterBlock(string exeName)
    {
        try
        {
            using var bk = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var k = bk.OpenSubKey($@"{Ifeo}\{Path.GetFileName(exeName)}");
            return k?.GetValue(SwatterMarker) != null;
        }
        catch { return false; }
    }

    public static bool IsBlocked(string exeName) => List().Contains(Path.GetFileName(exeName), StringComparer.OrdinalIgnoreCase);
}
