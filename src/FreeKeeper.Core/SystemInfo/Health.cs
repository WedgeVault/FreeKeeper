using System.Runtime.InteropServices;

namespace FreeKeeper.Core.SystemInfo;

public sealed class PhysicalDiskHealth
{
    public string Name { get; init; } = "";
    public string Kind { get; init; } = "";            // "NVMe SSD", "SSD", "Hard disk", "USB"
    public string Health { get; init; } = "Unknown";   // Healthy / Warning / Unhealthy / Unknown
    public string Status { get; init; } = "";          // operational status detail when not OK
    public long Size { get; init; }
    public int? TemperatureC { get; init; }
    public int? TemperatureMaxC { get; init; }
    public int? WearPercent { get; init; }              // SSD life used (0 = new)
    public long? PowerOnHours { get; init; }
    public long? ReadErrors { get; init; }
    public long? WriteErrors { get; init; }
    public bool PredictFailure { get; init; }
}

/// <summary>Drive health (SMART / NVMe health via Windows' storage WMI classes) and CPU load. No extra libraries.</summary>
public static class Health
{
    /// <summary>One entry per physical disk. Reliability counters (temperature, wear, hours) need admin.</summary>
    public static List<PhysicalDiskHealth> Disks()
    {
        var result = new List<PhysicalDiskHealth>();
        try
        {
            var locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator")!)!;
            dynamic svc = ((dynamic)locator).ConnectServer(".", @"root\Microsoft\Windows\Storage");

            var counters = new Dictionary<string, dynamic>();
            try
            {
                foreach (dynamic c in Each(svc.ExecQuery("SELECT * FROM MSFT_StorageReliabilityCounter")))
                {
                    string id = Str(c, "DeviceId");
                    if (id.Length > 0) counters[id] = c;
                }
            }
            catch { /* not admin, or not supported */ }

            var predict = PredictFailures();

            foreach (dynamic d in Each(svc.ExecQuery("SELECT * FROM MSFT_PhysicalDisk")))
            {
                string id = Str(d, "DeviceId");
                int media = Int(d, "MediaType") ?? 0;   // 3 HDD, 4 SSD, 5 SCM
                int bus = Int(d, "BusType") ?? 0;       // 7 USB, 11 SATA, 17 NVMe
                int health = Int(d, "HealthStatus") ?? 5; // 0 Healthy, 1 Warning, 2 Unhealthy
                int[] ops = Ints(d, "OperationalStatus");
                string kind = bus == 17 ? "NVMe SSD" : bus == 7 ? "USB drive" : media == 4 ? "SSD" : media == 3 ? "Hard disk" : "Drive";
                counters.TryGetValue(id, out var rc);
                string name = Str(d, "FriendlyName").Trim();
                bool fail = predict.Any(p => name.Length > 0 && p.Contains(name.Replace(" ", "_"), StringComparison.OrdinalIgnoreCase));

                result.Add(new PhysicalDiskHealth
                {
                    Name = name.Length > 0 ? name : $"Disk {id}",
                    Kind = kind,
                    Health = fail ? "Warning" : health switch { 0 => "Healthy", 1 => "Warning", 2 => "Unhealthy", _ => "Unknown" },
                    Status = string.Join(", ", ops.Where(o => o != 2).Select(OpName).Where(s => s.Length > 0)),
                    Size = Long(d, "Size") ?? 0,
                    TemperatureC = rc == null ? null : Positive(Int(rc, "Temperature")),
                    TemperatureMaxC = rc == null ? null : Positive(Int(rc, "TemperatureMax")),
                    WearPercent = rc == null ? null : Int(rc, "Wear"),
                    PowerOnHours = rc == null ? null : Long(rc, "PowerOnHours"),
                    ReadErrors = rc == null ? null : Long(rc, "ReadErrorsUncorrected"),
                    WriteErrors = rc == null ? null : Long(rc, "WriteErrorsUncorrected"),
                    PredictFailure = fail,
                });
            }
        }
        catch { /* WMI unavailable */ }
        return result.OrderBy(d => d.Name).ToList();
    }

    /// <summary>Classic ATA SMART "failure predicted" flags (root\wmi), as instance names.</summary>
    static List<string> PredictFailures()
    {
        var list = new List<string>();
        try
        {
            var locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator")!)!;
            dynamic svc = ((dynamic)locator).ConnectServer(".", @"root\wmi");
            foreach (dynamic p in Each(svc.ExecQuery("SELECT * FROM MSStorageDriver_FailurePredictStatus")))
                if (Bool(p, "PredictFailure")) list.Add(Str(p, "InstanceName"));
        }
        catch { }
        return list;
    }

    static int? Positive(int? v) => v is > 0 and < 150 ? v : null;

    static string OpName(int code) => code switch
    {
        3 => "Degraded", 5 => "Predictive failure", 6 => "Error", 7 => "Non-recoverable error", 10 => "Stopped",
        13 => "Lost communication", 0xD00A => "Transient error", 0xD012 => "Abnormal latency", _ => "",
    };

    // ----- tiny late-bound WMI helpers (SWbemObjectSet / SWbemObject via IDispatch) -----

    static IEnumerable<object> Each(dynamic set)
    {
        int count = set.Count;
        for (int i = 0; i < count; i++)
        {
            object o;
            try { o = set.ItemIndex(i); } catch { continue; }
            yield return o;
        }
    }

    static object? Prop(dynamic o, string name)
    {
        try { return o.Properties_.Item(name).Value; } catch { return null; }
    }

    static string Str(dynamic o, string name) => Prop(o, name)?.ToString() ?? "";
    static int? Int(dynamic o, string name) => Prop(o, name) is { } v ? Convert.ToInt32(v) : null;
    static long? Long(dynamic o, string name) => Prop(o, name) is { } v ? Convert.ToInt64(v) : null;
    static bool Bool(dynamic o, string name) => Prop(o, name) is bool b && b;
    static int[] Ints(dynamic o, string name) => Prop(o, name) is Array a ? a.Cast<object>().Select(Convert.ToInt32).ToArray() : [];

    // ----- CPU load from GetSystemTimes -----

    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    static long _lastIdle, _lastTotal;

    /// <summary>CPU use (0–100) since the previous call.</summary>
    public static double CpuPercent()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user)) return 0;
        long total = kernel + user; // kernel time includes idle
        long dIdle = idle - _lastIdle, dTotal = total - _lastTotal;
        _lastIdle = idle; _lastTotal = total;
        return dTotal <= 0 ? 0 : Math.Clamp(100.0 * (dTotal - dIdle) / dTotal, 0, 100);
    }
}
