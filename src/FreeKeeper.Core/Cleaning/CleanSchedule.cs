using System.Security;
using System.Security.Principal;
using System.Text.Json;
using System.Xml.Linq;
using FreeKeeper.Core.Util;

namespace FreeKeeper.Core.Cleaning;

public enum ScheduleFrequency { Daily, Weekly, Monthly }

public sealed record CleanSchedule(ScheduleFrequency Frequency, DayOfWeek Day, int DayOfMonth, TimeSpan Time)
{
    public string Describe()
    {
        var t = DateTime.Today.Add(Time).ToString("HH:mm");
        return Frequency switch
        {
            ScheduleFrequency.Daily => $"Every day at {t}",
            ScheduleFrequency.Weekly => $"Every {Day} at {t}",
            _ => $"On day {DayOfMonth} of every month at {t}",
        };
    }
}

/// <summary>
/// "Clean every Sunday at 3 am": a Task Scheduler task that runs FreeKeeper headless (no window, no tray app).
/// It runs as you, only while you're signed in, with admin rights so Windows' own temp folders can be cleaned.
/// </summary>
public static class CleanScheduler
{
    public const string TaskName = @"\FreeKeeper\Scheduled clean";
    const string Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    /// <summary>The current schedule, or null when there isn't one.</summary>
    public static CleanSchedule? Get(string taskName = TaskName)
    {
        try
        {
            var r = Shell.Run(Shell.SystemTool("schtasks.exe"), $"/Query /TN \"{taskName}\" /XML", 15_000);
            if (r.ExitCode != 0) return null;
            int start = r.Output.IndexOf("<Task", StringComparison.Ordinal);
            int end = r.Output.LastIndexOf("</Task>", StringComparison.Ordinal);
            return start < 0 || end < start ? null : FromXml(r.Output[start..(end + 7)]);
        }
        catch { return null; }
    }

    public static bool IsEnabled()
    {
        var r = Shell.Run(Shell.SystemTool("schtasks.exe"), $"/Query /TN \"{TaskName}\" /FO CSV /NH", 15_000);
        return r.ExitCode == 0 && !r.Output.Contains("\"Disabled\"", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Creates or replaces the task. <paramref name="exe"/> is FreeKeeper.exe; it's run with --scheduled-clean.</summary>
    public static void Set(CleanSchedule s, string exe)
    {
        var file = Path.Combine(Path.GetTempPath(), $"freekeeper-task-{Guid.NewGuid():N}.xml");
        try
        {
            File.WriteAllText(file, ToXml(s, exe), System.Text.Encoding.Unicode);
            var r = Shell.Run(Shell.SystemTool("schtasks.exe"), $"/Create /TN \"{TaskName}\" /XML \"{file}\" /F", 20_000);
            if (r.ExitCode != 0) throw new InvalidOperationException("Task Scheduler refused the schedule:\n\n" + r.Output.Trim());
        }
        finally { try { File.Delete(file); } catch { } }
        History.ActionLog.Add("Cleaner", $"Scheduled clean set: {s.Describe()}");
    }

    public static void Remove()
    {
        var r = Shell.Run(Shell.SystemTool("schtasks.exe"), $"/Delete /TN \"{TaskName}\" /F", 15_000);
        if (r.ExitCode == 0) History.ActionLog.Add("Cleaner", "Scheduled clean turned off");
        try
        {
            // Tidy up the now-empty \FreeKeeper folder in Task Scheduler (fails harmlessly if something else is in it).
            dynamic svc = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
            svc.Connect();
            svc.GetFolder("\\").DeleteFolder("FreeKeeper", 0);
        }
        catch { }
    }

    /// <summary>When it will next run, from Task Scheduler itself.</summary>
    public static DateTime? NextRun(CleanSchedule s, DateTime? from = null)
    {
        var now = from ?? DateTime.Now;
        var at = now.Date.Add(s.Time);
        switch (s.Frequency)
        {
            case ScheduleFrequency.Daily:
                return at > now ? at : at.AddDays(1);
            case ScheduleFrequency.Weekly:
                int add = ((int)s.Day - (int)now.DayOfWeek + 7) % 7;
                var w = at.AddDays(add);
                return w > now ? w : w.AddDays(7);
            default:
                for (int m = 0; m < 14; m++)
                {
                    var month = new DateTime(now.Year, now.Month, 1).AddMonths(m);
                    if (s.DayOfMonth > DateTime.DaysInMonth(month.Year, month.Month)) continue;
                    var d = month.AddDays(s.DayOfMonth - 1).Add(s.Time);
                    if (d > now) return d;
                }
                return null;
        }
    }

    public static string ToXml(CleanSchedule s, string exe)
    {
        XNamespace ns = Ns;
        var first = NextRun(s) ?? DateTime.Now.AddDays(1);
        XElement schedule = s.Frequency switch
        {
            ScheduleFrequency.Daily => new XElement(ns + "ScheduleByDay", new XElement(ns + "DaysInterval", 1)),
            ScheduleFrequency.Weekly => new XElement(ns + "ScheduleByWeek",
                new XElement(ns + "DaysOfWeek", new XElement(ns + s.Day.ToString())), new XElement(ns + "WeeksInterval", 1)),
            _ => new XElement(ns + "ScheduleByMonth",
                new XElement(ns + "DaysOfMonth", new XElement(ns + "Day", s.DayOfMonth)),
                new XElement(ns + "Months", Enum.GetNames<Month>().Select(m => new XElement(ns + m)))),
        };
        using var id = WindowsIdentity.GetCurrent();
        var doc = new XDocument(new XElement(ns + "Task", new XAttribute("version", "1.2"),
            new XElement(ns + "RegistrationInfo",
                new XElement(ns + "Author", "FreeKeeper"),
                new XElement(ns + "Description", "FreeKeeper: cleans the items ticked in FreeKeeper's Cleaner. Programs that are open are skipped, never closed.")),
            new XElement(ns + "Triggers",
                new XElement(ns + "CalendarTrigger",
                    new XElement(ns + "StartBoundary", first.ToString("yyyy-MM-ddTHH:mm:ss")),
                    new XElement(ns + "Enabled", true),
                    schedule)),
            new XElement(ns + "Principals",
                new XElement(ns + "Principal", new XAttribute("id", "Author"),
                    new XElement(ns + "UserId", id.User!.Value),
                    new XElement(ns + "LogonType", "InteractiveToken"),
                    new XElement(ns + "RunLevel", "HighestAvailable"))),
            new XElement(ns + "Settings",
                new XElement(ns + "MultipleInstancesPolicy", "IgnoreNew"),
                new XElement(ns + "DisallowStartIfOnBatteries", true),
                new XElement(ns + "StopIfGoingOnBatteries", false),
                new XElement(ns + "StartWhenAvailable", true),
                new XElement(ns + "RunOnlyIfNetworkAvailable", false),
                new XElement(ns + "IdleSettings", new XElement(ns + "StopOnIdleEnd", false), new XElement(ns + "RestartOnIdle", false)),
                new XElement(ns + "AllowStartOnDemand", true),
                new XElement(ns + "Enabled", true),
                new XElement(ns + "Hidden", false),
                new XElement(ns + "ExecutionTimeLimit", "PT1H"),
                new XElement(ns + "Priority", 7)),
            new XElement(ns + "Actions", new XAttribute("Context", "Author"),
                new XElement(ns + "Exec",
                    new XElement(ns + "Command", exe),
                    new XElement(ns + "Arguments", "--scheduled-clean")))));
        return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" + doc.Root!.ToString();
    }

    enum Month { January, February, March, April, May, June, July, August, September, October, November, December }

    public static CleanSchedule? FromXml(string xml)
    {
        if (xml.Length == 0) return null;
        XNamespace ns = Ns;
        var doc = XDocument.Parse(xml);
        var trig = doc.Descendants(ns + "CalendarTrigger").FirstOrDefault();
        if (trig == null) return null;
        var startText = trig.Element(ns + "StartBoundary")?.Value ?? "";
        var time = DateTime.TryParse(startText, out var st) ? st.TimeOfDay : new TimeSpan(3, 0, 0);
        if (trig.Element(ns + "ScheduleByWeek") is { } wk)
        {
            var dayName = wk.Element(ns + "DaysOfWeek")?.Elements().FirstOrDefault()?.Name.LocalName ?? "Sunday";
            return new CleanSchedule(ScheduleFrequency.Weekly, Enum.TryParse<DayOfWeek>(dayName, out var d) ? d : DayOfWeek.Sunday, 1, time);
        }
        if (trig.Element(ns + "ScheduleByMonth") is { } mo)
        {
            int.TryParse(mo.Element(ns + "DaysOfMonth")?.Elements().FirstOrDefault()?.Value, out var dom);
            return new CleanSchedule(ScheduleFrequency.Monthly, DayOfWeek.Sunday, Math.Clamp(dom, 1, 28), time);
        }
        return new CleanSchedule(ScheduleFrequency.Daily, DayOfWeek.Sunday, 1, time);
    }
}

/// <summary>Lifetime cleaning numbers, shared by the app and scheduled/command-line cleans (%APPDATA%\FreeKeeper\stats.json).</summary>
public sealed class CleanStats
{
    public DateTime? LastClean { get; set; }
    public long LastCleanBytes { get; set; }
    public long TotalCleanedBytes { get; set; }
    public bool LastWasScheduled { get; set; }

    static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FreeKeeper", "stats.json");
    static readonly object Gate = new();

    public static CleanStats Load()
    {
        try { lock (Gate) return File.Exists(FilePath) ? JsonSerializer.Deserialize<CleanStats>(File.ReadAllText(FilePath)) ?? new() : new(); }
        catch { return new(); }
    }

    public static void Record(long bytes, bool scheduled)
    {
        lock (Gate)
        {
            var s = Load();
            s.LastClean = DateTime.Now;
            s.LastCleanBytes = bytes;
            s.TotalCleanedBytes += bytes;
            s.LastWasScheduled = scheduled;
            Save(s);
        }
    }

    public static void Save(CleanStats s)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(s));
        }
        catch { }
    }

    public static bool Exists => File.Exists(FilePath);
}

/// <summary>What the Cleaner page has ticked, read straight from the app's settings file so headless runs clean the same things.</summary>
public static class CleanPrefs
{
    static string SettingsFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FreeKeeper", "settings.json");

    public static (HashSet<string>? Checked, List<string> CookieKeep, bool UseWinApp2) Read()
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(SettingsFile));
            var root = doc.RootElement;
            HashSet<string>? chk = root.TryGetProperty("CheckedRules", out var c) && c.ValueKind == JsonValueKind.Array
                ? c.EnumerateArray().Select(e => e.GetString() ?? "").ToHashSet() : null;
            var keep = root.TryGetProperty("CookieKeep", out var k) && k.ValueKind == JsonValueKind.Array
                ? k.EnumerateArray().Select(e => e.GetString() ?? "").Where(s => s.Length > 0).ToList() : [];
            bool wa = !root.TryGetProperty("UseWinApp2", out var w) || w.ValueKind != JsonValueKind.False;
            return (chk, keep, wa);
        }
        catch { return (null, [], true); }
    }
}

/// <summary>Runs a clean with no UI — used by the scheduled task and freekeeper-cli.</summary>
public static class HeadlessClean
{
    public sealed record Outcome(long Bytes, int Files, int Skipped, List<string> SkippedApps, List<RuleResult> Results);

    /// <summary>Cleans the rules ticked in the app (or the defaults). Programs that are open are skipped — never closed.</summary>
    public static Outcome Run(bool measureOnly, bool scheduled, Action<string>? log, IEnumerable<string>? onlyIds = null)
    {
        var (chk, keep, useWa) = CleanPrefs.Read();
        CookieCleaner.KeepList = keep;
        var all = RuleCatalog.All(includeWinApp2: useWa).Where(r => r.IsDetected()).ToList();
        var only = onlyIds?.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rules = all.Where(r => only != null ? only.Contains(r.Id) : chk?.Contains(r.Id) ?? r.DefaultOn).ToList();

        var running = CleanEngine.RunningApps(rules);
        if (!measureOnly && running.Count > 0)
        {
            rules = rules.Where(r => !running.ContainsKey(r.Group)).ToList();
            log?.Invoke("Skipping (open right now): " + string.Join(", ", running.Keys));
        }

        var progress = log == null ? null : new SyncProgress(p => { if (p.Current.Length > 0) log($"  {p.Current}"); });
        var results = (measureOnly ? CleanEngine.AnalyzeAsync(rules, progress, default) : CleanEngine.CleanAsync(rules, progress, default)).GetAwaiter().GetResult();
        long bytes = results.Sum(r => r.Bytes);
        int files = results.Sum(r => r.Files), skipped = results.Sum(r => r.Skipped);
        if (!measureOnly)
        {
            if (bytes > 0) History.ActionLog.Add("Cleaner", $"{(scheduled ? "Scheduled clean" : "Command-line clean")}: {Format.Bytes(bytes)} ({files:N0} files)");
            CleanStats.Record(bytes, scheduled);
        }
        return new Outcome(bytes, files, skipped, [.. running.Keys], results);
    }

    sealed class SyncProgress(Action<CleanProgress> report) : IProgress<CleanProgress>
    {
        public void Report(CleanProgress value) { lock (this) report(value); }
    }
}
