using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using FreeKeeper.Core.History;
using FreeKeeper.Core.Reg;
using Microsoft.Win32;

namespace FreeKeeper.Core.Services;

public enum ServiceStart { Boot, System, Automatic, AutomaticDelayed, Manual, Disabled, Unknown }

public sealed class ServiceInfo
{
    public required string Name { get; init; }
    public required string DisplayName { get; init; }
    public string Description { get; set; } = "";
    public string State { get; set; } = "";
    public bool IsRunning { get; set; }
    public ServiceStart Start { get; set; }
    public bool TriggerStart { get; set; }
    public int Pid { get; set; }
    public string ImagePath { get; set; } = "";
    /// <summary>The file that actually runs: the exe, or for svchost services the ServiceDll.</summary>
    public string? Binary { get; set; }
    public string Company { get; set; } = "";
    public bool IsMicrosoft { get; set; }
    public bool AcceptsStop { get; set; }
    public ServiceAdvice Advice { get; set; } = ServiceAdvice.None;
}

public static class ServiceManager
{
    const string ServicesKey = @"SYSTEM\CurrentControlSet\Services";

    /// <summary>Every Win32 service, with configuration read from the registry and the file that runs it.</summary>
    public static List<ServiceInfo> LoadAll()
    {
        var list = Enumerate();
        using var root = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(ServicesKey);
        Parallel.ForEach(list, new ParallelOptions { MaxDegreeOfParallelism = 4 }, s =>
        {
            try { ReadConfig(root, s); } catch { }
            s.Advice = ServiceAdvisor.For(s.Name);
        });
        return list;
    }

    public static void Refresh(ServiceInfo s)
    {
        var fresh = Enumerate().FirstOrDefault(x => x.Name.Equals(s.Name, StringComparison.OrdinalIgnoreCase));
        if (fresh != null)
        {
            s.State = fresh.State; s.IsRunning = fresh.IsRunning; s.Pid = fresh.Pid; s.AcceptsStop = fresh.AcceptsStop;
        }
        using var root = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(ServicesKey);
        try { ReadConfig(root, s, quick: true); } catch { }
    }

    static unsafe List<ServiceInfo> Enumerate()
    {
        var result = new List<ServiceInfo>();
        var scm = Svc.OpenSCManagerW(null, null, Svc.SC_MANAGER_CONNECT | Svc.SC_MANAGER_ENUMERATE_SERVICE);
        if (scm == IntPtr.Zero) throw new Win32Exception();
        try
        {
            int resume = 0;
            Svc.EnumServicesStatusExW(scm, 0, Svc.SERVICE_WIN32, 3, IntPtr.Zero, 0, out int needed, out _, ref resume, null);
            var buf = Marshal.AllocHGlobal(needed + 4096);
            try
            {
                resume = 0;
                if (!Svc.EnumServicesStatusExW(scm, 0, Svc.SERVICE_WIN32, 3, buf, needed + 4096, out _, out int count, ref resume, null))
                    throw new Win32Exception();
                var p = (Svc.ENUM_SERVICE_STATUS_PROCESSW*)buf;
                for (int i = 0; i < count; i++)
                {
                    var e = p[i];
                    // Skip per-user service templates (the real per-user instances carry a _xxxx suffix and are listed).
                    if ((e.Status.dwServiceType & 0x40) != 0 && (e.Status.dwServiceType & 0x80) == 0) continue;
                    result.Add(new ServiceInfo
                    {
                        Name = Marshal.PtrToStringUni(e.lpServiceName) ?? "",
                        DisplayName = Marshal.PtrToStringUni(e.lpDisplayName) ?? "",
                        State = StateText(e.Status.dwCurrentState),
                        IsRunning = e.Status.dwCurrentState == 4,
                        Pid = (int)e.Status.dwProcessId,
                        AcceptsStop = (e.Status.dwControlsAccepted & 1) != 0,
                    });
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        finally { Svc.CloseServiceHandle(scm); }
        return result;
    }

    static string StateText(uint s) => s switch
    {
        1 => "Stopped", 2 => "Starting", 3 => "Stopping", 4 => "Running", 5 => "Resuming", 6 => "Pausing", 7 => "Paused", _ => "",
    };

    static void ReadConfig(RegistryKey? root, ServiceInfo s, bool quick = false)
    {
        // Per-user instances (Foo_1a2b3) keep their config on the template key.
        using var key = root?.OpenSubKey(s.Name) ?? (s.Name.LastIndexOf('_') is > 0 and var i ? root?.OpenSubKey(s.Name[..i]) : null);
        if (key == null) { s.Start = ServiceStart.Unknown; return; }

        var start = key.GetValue("Start") is int v ? v : -1;
        var delayed = key.GetValue("DelayedAutostart") is int d && d != 0;
        s.Start = start switch
        {
            0 => ServiceStart.Boot, 1 => ServiceStart.System,
            2 => delayed ? ServiceStart.AutomaticDelayed : ServiceStart.Automatic,
            3 => ServiceStart.Manual, 4 => ServiceStart.Disabled, _ => ServiceStart.Unknown,
        };
        using (var t = key.OpenSubKey("TriggerInfo")) s.TriggerStart = t != null && t.SubKeyCount > 0;
        if (quick) return;

        s.Description = Indirect(key.GetValue("Description") as string ?? "");
        s.ImagePath = key.GetValue("ImagePath", "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
        var exe = ExeFromImagePath(s.ImagePath);
        if (exe != null && Path.GetFileName(exe).Equals("svchost.exe", StringComparison.OrdinalIgnoreCase))
        {
            using var par = key.OpenSubKey("Parameters");
            var dll = par?.GetValue("ServiceDll") as string ?? key.GetValue("ServiceDll") as string;
            if (!string.IsNullOrEmpty(dll)) exe = NormalizePath(Environment.ExpandEnvironmentVariables(dll));
        }
        s.Binary = exe;
        if (exe != null && File.Exists(exe))
        {
            try
            {
                var vi = FileVersionInfo.GetVersionInfo(exe);
                s.Company = vi.CompanyName?.Trim() ?? "";
            }
            catch { }
        }
        s.IsMicrosoft = s.Company.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase);
    }

    static unsafe string Indirect(string text)
    {
        if (!text.StartsWith('@')) return text;
        var buf = stackalloc char[1024];
        return Svc.SHLoadIndirectString(text, buf, 1024, IntPtr.Zero) == 0 ? new string(buf) : "";
    }

    /// <summary>"\SystemRoot\…", "system32\…", quoted paths with arguments → a real file path.</summary>
    public static string? ExeFromImagePath(string imagePath)
    {
        var p = imagePath.Trim();
        if (p.Length == 0) return null;
        string file;
        if (p.StartsWith('"'))
        {
            var end = p.IndexOf('"', 1);
            file = end > 0 ? p[1..end] : p.Trim('"');
        }
        else
        {
            var exe = p.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            file = exe > 0 ? p[..(exe + 4)] : p.Split(' ')[0];
        }
        return NormalizePath(Environment.ExpandEnvironmentVariables(file));
    }

    static string NormalizePath(string p)
    {
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (p.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) p = Path.Combine(win, p[12..]);
        else if (p.StartsWith(@"\??\")) p = p[4..];
        else if (p.StartsWith(@"system32\", StringComparison.OrdinalIgnoreCase)) p = Path.Combine(win, p);
        return p;
    }

    // ---------- control ----------

    public static void Start(ServiceInfo s)
    {
        WithService(s.Name, Svc.SERVICE_START | Svc.SERVICE_QUERY_STATUS, h =>
        {
            if (!Svc.StartServiceW(h, 0, IntPtr.Zero))
            {
                var err = Marshal.GetLastWin32Error();
                if (err != 1056) throw Friendly(err, s); // 1056 = already running
            }
            WaitFor(h, 4);
        });
        ActionLog.Add("Services", $"Started {s.DisplayName}");
    }

    public static void Stop(ServiceInfo s)
    {
        WithService(s.Name, Svc.SERVICE_STOP | Svc.SERVICE_QUERY_STATUS, h =>
        {
            if (!Svc.ControlService(h, 1, out _))
            {
                var err = Marshal.GetLastWin32Error();
                if (err != 1062) throw Friendly(err, s); // 1062 = not running
            }
            WaitFor(h, 1);
        });
        ActionLog.Add("Services", $"Stopped {s.DisplayName}");
    }

    public static void Restart(ServiceInfo s)
    {
        Stop(s);
        Start(s);
    }

    /// <summary>Changes the startup type, after saving the old setting so History can put it back.</summary>
    public static void SetStartType(ServiceInfo s, ServiceStart start, bool log = true)
    {
        if (start is not (ServiceStart.Automatic or ServiceStart.AutomaticDelayed or ServiceStart.Manual or ServiceStart.Disabled))
            throw new ArgumentException("Unsupported start type");
        string? backup = null;
        if (log)
        {
            var reg = new RegFile();
            var keyPath = $@"HKEY_LOCAL_MACHINE\{ServicesKey}\{s.Name}";
            reg.Comment($"FreeKeeper backup: start type of {s.DisplayName} was {Describe(s.Start)}");
            reg.AddValue(keyPath, "Start");
            reg.AddValue(keyPath, "DelayedAutostart");
            backup = reg.SaveBackup($"service {s.Name}");
        }
        var previous = s.Start;
        WithService(s.Name, Svc.SERVICE_CHANGE_CONFIG, h =>
        {
            uint type = start switch { ServiceStart.Disabled => 4, ServiceStart.Manual => 3, _ => 2 };
            if (!Svc.ChangeServiceConfigW(h, Svc.SERVICE_NO_CHANGE, type, Svc.SERVICE_NO_CHANGE, null, null, IntPtr.Zero, null, null, null, null))
                throw Friendly(Marshal.GetLastWin32Error(), s);
            if (type == 2)
            {
                int delayed = start == ServiceStart.AutomaticDelayed ? 1 : 0;
                Svc.ChangeServiceConfig2W(h, 3, ref delayed);
            }
        });
        s.Start = start;
        if (log)
            ActionLog.Add("Services", $"Changed {s.DisplayName} from {Describe(previous)} to {Describe(start)}", backup,
                $"service|{s.Name}|{previous}");
    }

    /// <summary>Restores a start type saved in a History entry ("service|name|Manual").</summary>
    public static bool RestoreFromHint(string hint)
    {
        var parts = hint.Split('|');
        if (parts.Length != 3 || parts[0] != "service" || !Enum.TryParse<ServiceStart>(parts[2], out var start)) return false;
        var s = Enumerate().FirstOrDefault(x => x.Name.Equals(parts[1], StringComparison.OrdinalIgnoreCase));
        if (s == null) return false;
        s.Start = ServiceStart.Unknown;
        if (start is ServiceStart.Boot or ServiceStart.System or ServiceStart.Unknown) return false;
        SetStartType(s, start, log: false);
        return true;
    }

    public static string Describe(ServiceStart s) => s switch
    {
        ServiceStart.Automatic => "Automatic",
        ServiceStart.AutomaticDelayed => "Automatic (delayed)",
        ServiceStart.Manual => "Manual",
        ServiceStart.Disabled => "Disabled",
        ServiceStart.Boot => "Boot",
        ServiceStart.System => "System",
        _ => "Unknown",
    };

    static void WithService(string name, uint access, Action<IntPtr> action)
    {
        var scm = Svc.OpenSCManagerW(null, null, Svc.SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero) throw new Win32Exception();
        try
        {
            var h = Svc.OpenServiceW(scm, name, access);
            if (h == IntPtr.Zero)
            {
                var err = Marshal.GetLastWin32Error();
                throw new InvalidOperationException(err == 5
                    ? "Windows won't let FreeKeeper change this service (access denied). Some services are protected even from administrators."
                    : new Win32Exception(err).Message);
            }
            try { action(h); }
            finally { Svc.CloseServiceHandle(h); }
        }
        finally { Svc.CloseServiceHandle(scm); }
    }

    static void WaitFor(IntPtr h, uint state)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 20_000)
        {
            if (Svc.QueryServiceStatusEx(h, 0, out var st, Marshal.SizeOf<Svc.SERVICE_STATUS_PROCESS>(), out _) && st.dwCurrentState == state) return;
            Thread.Sleep(150);
        }
        throw new TimeoutException("The service didn't respond in 20 seconds. It may still finish on its own — press Refresh in a moment.");
    }

    static Exception Friendly(int err, ServiceInfo s) => new InvalidOperationException(err switch
    {
        5 => $"Windows won't let FreeKeeper change \"{s.DisplayName}\" (access denied).",
        1051 => $"Other running services depend on \"{s.DisplayName}\". Stop those first.",
        1058 => $"\"{s.DisplayName}\" is disabled. Change its startup type first.",
        1052 => $"\"{s.DisplayName}\" doesn't accept that command right now.",
        _ => new Win32Exception(err).Message,
    });

    static unsafe class Svc
    {
        public const uint SC_MANAGER_CONNECT = 0x0001, SC_MANAGER_ENUMERATE_SERVICE = 0x0004;
        public const uint SERVICE_QUERY_STATUS = 0x0004, SERVICE_START = 0x0010, SERVICE_STOP = 0x0020, SERVICE_CHANGE_CONFIG = 0x0002;
        public const uint SERVICE_WIN32 = 0x30, SERVICE_NO_CHANGE = 0xFFFFFFFF;

        [StructLayout(LayoutKind.Sequential)]
        public struct SERVICE_STATUS_PROCESS
        {
            public uint dwServiceType, dwCurrentState, dwControlsAccepted, dwWin32ExitCode, dwServiceSpecificExitCode,
                dwCheckPoint, dwWaitHint, dwProcessId, dwServiceFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct ENUM_SERVICE_STATUS_PROCESSW
        {
            public IntPtr lpServiceName, lpDisplayName;
            public SERVICE_STATUS_PROCESS Status;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct SERVICE_STATUS
        {
            public uint dwServiceType, dwCurrentState, dwControlsAccepted, dwWin32ExitCode, dwServiceSpecificExitCode, dwCheckPoint, dwWaitHint;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr OpenSCManagerW(string? machine, string? db, uint access);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr OpenServiceW(IntPtr scm, string name, uint access);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool CloseServiceHandle(IntPtr h);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool EnumServicesStatusExW(IntPtr scm, int infoLevel, uint type, uint state, IntPtr buf, int bufSize,
            out int needed, out int returned, ref int resume, string? group);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool QueryServiceStatusEx(IntPtr h, int level, out SERVICE_STATUS_PROCESS status, int size, out int needed);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool StartServiceW(IntPtr h, int argc, IntPtr argv);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool ControlService(IntPtr h, uint control, out SERVICE_STATUS status);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool ChangeServiceConfigW(IntPtr h, uint type, uint start, uint error, string? binary, string? group,
            IntPtr tag, string? deps, string? account, string? password, string? display);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool ChangeServiceConfig2W(IntPtr h, uint infoLevel, ref int info);

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        public static extern int SHLoadIndirectString(string source, char* outBuf, int cchOutBuf, IntPtr reserved);
    }
}
