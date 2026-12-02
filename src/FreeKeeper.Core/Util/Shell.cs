using System.Diagnostics;
using System.Security.Principal;
using System.Text;

namespace FreeKeeper.Core.Util;

public static class Shell
{
    public sealed record RunResult(int ExitCode, string Output);

    /// <summary>Runs a console tool hidden and waits for it.</summary>
    public static RunResult Run(string file, string args, int timeoutMs = 60_000)
    {
        var psi = new ProcessStartInfo(file, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutMs)) { try { p.Kill(true); } catch { } return new RunResult(-1, "timed out"); }
        return new RunResult(p.ExitCode, stdout.Result + stderr.Result);
    }

    /// <summary>Runs a PowerShell script (5.1, no profile) and returns stdout.</summary>
    public static RunResult PowerShell(string script, int timeoutMs = 120_000)
    {
        var full = "[Console]::OutputEncoding=[Text.Encoding]::UTF8;$ProgressPreference='SilentlyContinue';" + script;
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(full));
        var ps = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        return Run(ps, $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}", timeoutMs);
    }

    public static string SystemTool(string exe) => Path.Combine(Environment.SystemDirectory, exe);

    /// <summary>Sends files or folders to the Recycle Bin. Returns true when the shell reports success.</summary>
    public static bool Recycle(IEnumerable<string> paths)
    {
        var from = string.Join("\0", paths) + "\0\0";
        var op = new Native.SHFILEOPSTRUCT
        {
            wFunc = 3, // FO_DELETE
            pFrom = from,
            fFlags = 0x0040 | 0x0010 | 0x0004 | 0x0400, // ALLOWUNDO | NOCONFIRMATION | SILENT | NOERRORUI
        };
        return Native.SHFileOperationW(ref op) == 0 && op.fAnyOperationsAborted == 0;
    }

    public static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    public static void OpenInExplorer(string path)
    {
        if (File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"");
        else if (Directory.Exists(path)) Process.Start("explorer.exe", $"\"{path}\"");
    }

    public static bool IsAdmin
    {
        get
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }
}
