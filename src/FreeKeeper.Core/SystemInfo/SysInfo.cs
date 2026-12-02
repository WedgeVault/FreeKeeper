using System.Text.RegularExpressions;
using FreeKeeper.Core.Util;
using Microsoft.Win32;

namespace FreeKeeper.Core.SystemInfo;

public static partial class SysInfo
{
    static RegistryKey Lm => RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);

    public static string OsName()
    {
        try
        {
            using var lm = Lm;
            using var k = lm.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            var product = k?.GetValue("ProductName") as string ?? "Windows";
            int.TryParse(k?.GetValue("CurrentBuildNumber") as string, out var build);
            if (build >= 22000) product = product.Replace("Windows 10", "Windows 11");
            var display = k?.GetValue("DisplayVersion") as string;
            var bits = Environment.Is64BitOperatingSystem ? "64-bit" : "32-bit";
            return display != null ? $"{product} {bits} ({display})" : $"{product} {bits}";
        }
        catch { return Environment.OSVersion.VersionString; }
    }

    public static string Cpu()
    {
        try
        {
            using var lm = Lm;
            using var k = lm.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            var name = (k?.GetValue("ProcessorNameString") as string ?? "").Trim();
            name = Spaces().Replace(name, " ");
            name = name.Replace("(R)", "").Replace("(TM)", "").Replace(" CPU", "");
            name = Regex.Replace(name, @"\s+\d+-Core Processor", "");
            return name.Length > 0 ? name : $"{Environment.ProcessorCount} logical processors";
        }
        catch { return $"{Environment.ProcessorCount} logical processors"; }
    }

    public static (ulong Total, ulong Available) Memory()
    {
        var m = new Native.MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.MEMORYSTATUSEX>() };
        return Native.GlobalMemoryStatusEx(ref m) ? (m.ullTotalPhys, m.ullAvailPhys) : (0, 0);
    }

    public static string Gpu()
    {
        try
        {
            using var lm = Lm;
            using var cls = lm.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (cls == null) return "";
            var names = new List<string>();
            foreach (var sub in cls.GetSubKeyNames().Where(s => s.Length == 4 && s.All(char.IsDigit)))
            {
                try
                {
                    using var k = cls.OpenSubKey(sub);
                    if (k?.GetValue("DriverDesc") is string d && !d.Contains("Basic Display") && !d.Contains("Remote"))
                    {
                        d = d.Replace("(R)", "").Replace("(TM)", "").Trim();
                        if (!names.Contains(d)) names.Add(d);
                    }
                }
                catch { }
            }
            return string.Join(" · ", names.Take(2));
        }
        catch { return ""; }
    }

    public static TimeSpan Uptime => TimeSpan.FromMilliseconds(Environment.TickCount64);

    public static List<DriveInfo> Drives() =>
        DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable && SafeReady(d)).ToList();

    static bool SafeReady(DriveInfo d) { try { return d.IsReady; } catch { return false; } }

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex Spaces();
}
