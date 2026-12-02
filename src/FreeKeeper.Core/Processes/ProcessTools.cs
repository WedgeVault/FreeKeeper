using System.Diagnostics;
using FreeKeeper.Core.History;
using FreeKeeper.Core.Util;

namespace FreeKeeper.Core.Processes;

public static class ProcessTools
{
    /// <summary>Killing these takes Windows down with them.</summary>
    public static readonly HashSet<string> Critical = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Registry", "Memory Compression", "Secure System", "smss.exe", "csrss.exe", "wininit.exe",
        "services.exe", "lsass.exe", "winlogon.exe", "lsaiso.exe",
    };

    public static unsafe string? GetPath(int pid)
    {
        var h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var buf = stackalloc char[1024];
            int size = 1024;
            return Native.QueryFullProcessImageNameW(h, 0, buf, ref size) ? new string(buf, 0, size) : null;
        }
        finally { Native.CloseHandle(h); }
    }

    public static void Kill(int pid, string name, bool tree)
    {
        using var p = Process.GetProcessById(pid);
        p.Kill(tree);
        ActionLog.Add("Processes", tree ? $"Ended process tree {name} (PID {pid})" : $"Ended {name} (PID {pid})");
    }

    public static bool Suspend(int pid) => WithHandle(pid, Native.PROCESS_SUSPEND_RESUME, h => Native.NtSuspendProcess(h) == 0);
    public static bool Resume(int pid) => WithHandle(pid, Native.PROCESS_SUSPEND_RESUME, h => Native.NtResumeProcess(h) == 0);

    public static void SetPriority(int pid, ProcessPriorityClass priority)
    {
        using var p = Process.GetProcessById(pid);
        p.PriorityClass = priority;
    }

    static bool WithHandle(int pid, uint access, Func<IntPtr, bool> action)
    {
        var h = Native.OpenProcess(access, false, pid);
        if (h == IntPtr.Zero) return false;
        try { return action(h); }
        finally { Native.CloseHandle(h); }
    }

    /// <summary>Ends Explorer and lets Windows restart the shell (fixes a frozen taskbar).</summary>
    public static async Task RestartExplorerAsync()
    {
        foreach (var p in Process.GetProcessesByName("explorer"))
            using (p) { try { p.Kill(); } catch { } }
        for (int i = 0; i < 10; i++)
        {
            await Task.Delay(500);
            var ps = Process.GetProcessesByName("explorer");
            foreach (var p in ps) p.Dispose();
            if (ps.Length > 0) return;
        }
        // Windows didn't bring it back on its own.
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = true });
    }

    public static (string Description, string Company) VersionInfo(string? path)
    {
        if (string.IsNullOrEmpty(path)) return ("", "");
        try
        {
            var vi = FileVersionInfo.GetVersionInfo(path);
            return (vi.FileDescription?.Trim() ?? "", vi.CompanyName?.Trim() ?? "");
        }
        catch { return ("", ""); }
    }
}
