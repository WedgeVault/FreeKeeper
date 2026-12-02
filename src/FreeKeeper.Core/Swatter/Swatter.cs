using System.Diagnostics;
using System.IO.Enumeration;
using System.Text.Json;
using FreeKeeper.Core.Blocking;
using FreeKeeper.Core.Cleaning;
using FreeKeeper.Core.History;
using FreeKeeper.Core.Privacy;
using FreeKeeper.Core.Reg;
using FreeKeeper.Core.Services;
using FreeKeeper.Core.Startup;
using FreeKeeper.Core.Util;
using Microsoft.Win32;

namespace FreeKeeper.Core.Swatter;

/// <summary>What one swat changed, so unswat can put back exactly that.</summary>
public sealed class SwatRecord
{
    public DateTime When { get; set; }
    public List<string> Blocked { get; set; } = [];
    public List<string[]> Services { get; set; } = [];       // [name, previous ServiceStart]
    public List<string> Tasks { get; set; } = [];             // task paths that were enabled and are now disabled
    public List<string[]> Startup { get; set; } = [];         // [name, location] switched off
    public List<string?[]> Settings { get; set; } = [];       // [key, name, type, base64 data or null when it didn't exist]
    public List<string> RemovedApps { get; set; } = [];
}

/// <summary>Everything FreeKeeper needs to know about the PC to show which slop is present (gathered once, in the background).</summary>
public sealed class SlopScan
{
    public required List<ServiceInfo> Services { get; init; }
    public required List<string> Tasks { get; init; }                     // full task paths
    public required HashSet<string> DisabledTasks { get; init; }
    public required List<StartupEntry> Startup { get; init; }
    public required List<(string Name, string FullName)> Apps { get; init; }
    public required HashSet<string> Running { get; init; }

    public IEnumerable<ServiceInfo> MatchServices(SlopItem i) => Services.Where(s => i.Services.Any(p => Like(s.Name, p)));
    public IEnumerable<string> MatchTasks(SlopItem i) => Tasks.Where(t => i.Tasks.Any(p => Like(t, p)));
    public IEnumerable<StartupEntry> MatchStartup(SlopItem i) =>
        Startup.Where(e => e.Kind != StartupKind.Task && i.Startup.Any(p => Like(e.Name, p) || Like(Path.GetFileNameWithoutExtension(e.FolderFile ?? ""), p)));
    public IEnumerable<(string Name, string FullName)> MatchApps(SlopItem i) => Apps.Where(a => i.StoreApps.Any(p => Like(a.Name, p)));
    public IEnumerable<string> MatchRunning(SlopItem i) =>
        i.Kill.Concat(i.Block.Select(Path.GetFileNameWithoutExtension)).OfType<string>().Where(Running.Contains).Distinct(StringComparer.OrdinalIgnoreCase);

    // MatchesSimpleExpression treats '\x27 as an escape, so task paths need their backslashes doubled.
    public static bool Like(string text, string pattern) => FileSystemName.MatchesSimpleExpression(pattern.Replace(@"\", @"\\"), text, ignoreCase: true);

    /// <summary>True when any trace of the item is on this PC.</summary>
    public bool IsPresent(SlopItem i) =>
        i.Detect.Any(d => PathExpander.Expand(d).Any(p => File.Exists(p) || Directory.Exists(p)))
        || MatchServices(i).Any() || MatchTasks(i).Any() || MatchStartup(i).Any() || MatchApps(i).Any() || MatchRunning(i).Any()
        || i.Block.Any(LaunchBlocker.IsBlocked);
}

public sealed record SwatResult(int Done, List<string> Problems);

public static class Swatter
{
    /// <summary>Test aid: a different state file.</summary>
    public static string? StateFileOverride { get; set; }
    static string StateFile => StateFileOverride ?? Path.Combine(ActionLog.DataDir, "swatter.json");
    public static string RequestDir => Path.Combine(ActionLog.DataDir, "Requests");
    public const string HelperTask = @"\FreeKeeper\Slop Swatter helper";
    static readonly object Gate = new();

    // ---------- state ----------

    public static Dictionary<string, SwatRecord> Load()
    {
        try
        {
            lock (Gate)
                return File.Exists(StateFile)
                    ? JsonSerializer.Deserialize<Dictionary<string, SwatRecord>>(File.ReadAllText(StateFile)) ?? []
                    : [];
        }
        catch { return []; }
    }

    static void Save(Dictionary<string, SwatRecord> state)
    {
        lock (Gate)
        {
            Directory.CreateDirectory(ActionLog.DataDir);
            File.WriteAllText(StateFile, JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    /// <summary>Exe names that the Swatter blocks (so the launch notice offers "Allow it this time?").</summary>
    public static HashSet<string> SwatterBlocks() =>
        Load().Values.SelectMany(r => r.Blocked).ToHashSet(StringComparer.OrdinalIgnoreCase);

    // ---------- scanning ----------

    public static SlopScan Scan()
    {
        var services = new List<ServiceInfo>();
        try { services = ServiceManager.LoadAll(); } catch { }
        var (tasks, disabled) = AllTasks();
        var startup = new List<StartupEntry>();
        try { startup = StartupManager.LoadAll(false); } catch { }
        var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses()) using (p) { try { running.Add(p.ProcessName); } catch { } }
        return new SlopScan { Services = services, Tasks = tasks, DisabledTasks = disabled, Startup = startup, Apps = StoreApps(), Running = running };
    }

    static (List<string> All, HashSet<string> Disabled) AllTasks()
    {
        var all = new List<string>();
        var disabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            dynamic svc = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
            svc.Connect();
            void Walk(dynamic folder, int depth)
            {
                if (depth > 8) return;
                try
                {
                    foreach (dynamic t in folder.GetTasks(1)) // 1 = include hidden
                    {
                        string path = t.Path;
                        all.Add(path);
                        if (!(bool)t.Enabled) disabled.Add(path);
                    }
                }
                catch { }
                try { foreach (dynamic f in folder.GetFolders(0)) Walk(f, depth + 1); } catch { }
            }
            Walk(svc.GetFolder("\\"), 0);
        }
        catch { }
        return (all, disabled);
    }

    static List<(string Name, string FullName)> StoreApps()
    {
        var list = new List<(string, string)>();
        try
        {
            var r = Shell.PowerShell("Get-AppxPackage | ForEach-Object { $_.Name + '|' + $_.PackageFullName }", 60_000);
            foreach (var line in r.Output.Split('\n'))
            {
                var parts = line.Trim().Split('|');
                if (parts.Length == 2 && parts[0].Length > 0) list.Add((parts[0], parts[1]));
            }
        }
        catch { }
        return list;
    }

    // ---------- actions ----------

    /// <summary>Ends the item's processes right now (no other changes).</summary>
    public static int KillNow(SlopItem item)
    {
        int n = 0;
        foreach (var name in item.Kill.Concat(item.Block.Select(Path.GetFileNameWithoutExtension)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
            foreach (var p in Process.GetProcessesByName(name))
                using (p) { try { p.Kill(true); n++; } catch { } }
        return n;
    }

    public static SwatResult Swat(SlopItem item, SlopScan scan, string keeperExe)
    {
        var problems = new List<string>();
        var rec = new SwatRecord { When = DateTime.Now };
        int done = 0;

        // Settings first (with a .reg backup in History), so nothing restarts itself while we work.
        if (item.Settings.Length > 0)
        {
            var reg = new RegFile();
            reg.Comment($"FreeKeeper Slop Swatter: settings before swatting {item.Name}");
            foreach (var s in item.Settings)
            {
                using (var k = RegPath.Open(s.Key))
                {
                    var old = k == null ? null : RegRaw.Read(k, s.Name);
                    reg.AddRaw(s.Key, [(s.Name, old?.Type ?? 4, old?.Data)]);
                    rec.Settings.Add([s.Key, s.Name, (old?.Type ?? 0).ToString(), old == null ? null : Convert.ToBase64String(old.Value.Data)]);
                }
                try
                {
                    if (!RegPath.TryParse(s.Key, out var hive, out var sub)) continue;
                    using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
                    using var key = root.CreateSubKey(sub, writable: true);
                    key.SetValue(s.Name, s.OnValue, RegistryValueKind.DWord);
                    done++;
                }
                catch (Exception ex) { problems.Add($"{s.Name}: {ex.Message}"); }
            }
            ActionLog.Add("Slop Swatter", $"{item.Name}: changed {item.Settings.Length} settings", reg.SaveBackup($"Swatter {item.Name}"));
        }

        foreach (var e in scan.MatchStartup(item).Where(e => e.Enabled))
        {
            try { StartupManager.SetEnabled(e, false); rec.Startup.Add([e.Name, e.Location]); done++; }
            catch (Exception ex) { problems.Add($"{e.Name}: {ex.Message}"); }
        }

        foreach (var t in scan.MatchTasks(item).Where(t => !scan.DisabledTasks.Contains(t)))
        {
            if (SetTask(t, false)) { rec.Tasks.Add(t); done++; }
            else problems.Add($"Task {t} couldn't be disabled");
        }

        foreach (var s in scan.MatchServices(item))
        {
            try
            {
                if (s.Start != ServiceStart.Disabled)
                {
                    var prev = s.Start;
                    ServiceManager.SetStartType(s, ServiceStart.Disabled);
                    rec.Services.Add([s.Name, prev.ToString()]);
                    done++;
                }
                if (s.IsRunning) { try { ServiceManager.Stop(s); } catch { } }
            }
            catch (Exception ex) { problems.Add($"{s.DisplayName}: {ex.Message}"); }
        }

        if (item.Block.Length > 0)
        {
            EnsureHelperTask(keeperExe);
            foreach (var exe in item.Block)
            {
                try { LaunchBlocker.Block(exe, swatter: true); rec.Blocked.Add(exe); done++; }
                catch (Exception ex) { problems.Add($"{exe}: {ex.Message}"); }
            }
        }

        done += KillNow(item);

        var apps = scan.MatchApps(item).ToList();
        if (apps.Count > 0)
        {
            var script = string.Join(";", apps.Select(a => $"try {{ Remove-AppxPackage -Package '{a.FullName.Replace("'", "''")}' -ErrorAction Stop; '{a.Name}|ok' }} catch {{ '{a.Name}|' + $_.Exception.Message }}"));
            var r = Shell.PowerShell(script, 180_000);
            foreach (var line in r.Output.Split('\n').Select(l => l.Trim()).Where(l => l.Contains('|')))
            {
                var p = line.Split('|', 2);
                if (p[1] == "ok") { rec.RemovedApps.Add(p[0]); done++; }
                else problems.Add($"{p[0]}: {p[1]}");
            }
        }

        var state = Load();
        if (state.TryGetValue(item.Id, out var existing)) Merge(existing, rec); else state[item.Id] = rec;
        Save(state);
        ActionLog.Add("Slop Swatter", $"Swatted {item.Name}" + (rec.RemovedApps.Count > 0 ? $" (removed {string.Join(", ", rec.RemovedApps)})" : ""));
        return new SwatResult(done, problems);
    }

    static void Merge(SwatRecord into, SwatRecord add)
    {
        into.Blocked = into.Blocked.Union(add.Blocked, StringComparer.OrdinalIgnoreCase).ToList();
        into.Services.AddRange(add.Services.Where(s => !into.Services.Any(o => o[0] == s[0])));
        into.Tasks = into.Tasks.Union(add.Tasks).ToList();
        into.Startup.AddRange(add.Startup);
        into.Settings.AddRange(add.Settings.Where(s => !into.Settings.Any(o => o[0] == s[0] && o[1] == s[1])));
        into.RemovedApps = into.RemovedApps.Union(add.RemovedApps).ToList();
    }

    /// <summary>Puts back everything a swat changed (removed Store apps excepted — those come back from the Store).</summary>
    public static SwatResult Unswat(SlopItem item, SlopScan scan)
    {
        var state = Load();
        if (!state.TryGetValue(item.Id, out var rec)) return new SwatResult(0, ["It isn't swatted."]);
        var problems = new List<string>();
        int done = 0;

        foreach (var exe in rec.Blocked)
        {
            try { LaunchBlocker.Unblock(exe); done++; } catch (Exception ex) { problems.Add($"{exe}: {ex.Message}"); }
        }
        foreach (var sv in rec.Services)
        {
            var s = scan.Services.FirstOrDefault(x => x.Name.Equals(sv[0], StringComparison.OrdinalIgnoreCase));
            if (s == null || !Enum.TryParse<ServiceStart>(sv[1], out var prev) || prev is ServiceStart.Boot or ServiceStart.System or ServiceStart.Unknown) continue;
            try { ServiceManager.SetStartType(s, prev); done++; } catch (Exception ex) { problems.Add($"{s.DisplayName}: {ex.Message}"); }
        }
        foreach (var t in rec.Tasks)
        {
            if (SetTask(t, true)) done++; else problems.Add($"Task {t} couldn't be re-enabled");
        }
        foreach (var st in rec.Startup)
        {
            var e = scan.Startup.FirstOrDefault(x => x.Name == st[0] && x.Location == st[1]);
            if (e == null) continue;
            try { StartupManager.SetEnabled(e, true); done++; } catch (Exception ex) { problems.Add($"{e.Name}: {ex.Message}"); }
        }
        foreach (var s in rec.Settings)
        {
            try
            {
                if (!RegPath.TryParse(s[0]!, out var hive, out var sub)) continue;
                using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
                if (s[3] == null)
                {
                    using var k = root.OpenSubKey(sub, writable: true);
                    k?.DeleteValue(s[1]!, throwOnMissingValue: false);
                }
                else
                {
                    using var k = root.CreateSubKey(sub, writable: true);
                    var data = Convert.FromBase64String(s[3]!);
                    var kind = (RegistryValueKind)int.Parse(s[2]!);
                    object value = kind switch
                    {
                        RegistryValueKind.DWord => BitConverter.ToInt32(data),
                        RegistryValueKind.QWord => BitConverter.ToInt64(data),
                        RegistryValueKind.String or RegistryValueKind.ExpandString => System.Text.Encoding.Unicode.GetString(data).TrimEnd('\0'),
                        _ => data,
                    };
                    k.SetValue(s[1]!, value, kind);
                }
                done++;
            }
            catch (Exception ex) { problems.Add($"{s[1]}: {ex.Message}"); }
        }

        state.Remove(item.Id);
        Save(state);
        ActionLog.Add("Slop Swatter", $"Unswatted {item.Name}" + (rec.RemovedApps.Count > 0 ? $" (reinstall {string.Join(", ", rec.RemovedApps)} from the Microsoft Store if you want them back)" : ""));
        if (rec.RemovedApps.Count > 0) problems.Add($"Removed apps aren't put back automatically — get {string.Join(", ", rec.RemovedApps)} from the Microsoft Store if you want them.");
        return new SwatResult(done, problems);
    }

    static bool SetTask(string path, bool enabled)
    {
        var r = Shell.Run(Shell.SystemTool("schtasks.exe"), $"/Change /TN \"{path}\" {(enabled ? "/ENABLE" : "/DISABLE")}", 20_000);
        return r.ExitCode == 0;
    }

    // ---------- "Allow it this time?" ----------

    /// <summary>
    /// The elevated helper is a Task Scheduler task that runs "FreeKeeper.exe --swatter-helper" on request, with no UAC prompt
    /// (it's registered by FreeKeeper while running as admin, for this user only). The helper only ever lifts blocks the Swatter made.
    /// </summary>
    public static void EnsureHelperTask(string keeperExe)
    {
        Directory.CreateDirectory(RequestDir);
        var check = Shell.Run(Shell.SystemTool("schtasks.exe"), $"/Query /TN \"{HelperTask}\" /XML", 15_000);
        if (check.ExitCode == 0 && check.Output.Contains(keeperExe, StringComparison.OrdinalIgnoreCase)) return;

        using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
        var xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Author>FreeKeeper</Author><Description>FreeKeeper Slop Swatter: lifts a block when you choose "Allow it this time", and puts it back when the program closes.</Description></RegistrationInfo>
              <Triggers />
              <Principals><Principal id="Author"><UserId>{id.User!.Value}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
              <Settings>
                <MultipleInstancesPolicy>Queue</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>true</Hidden>
                <ExecutionTimeLimit>PT72H</ExecutionTimeLimit>
                <Priority>5</Priority>
              </Settings>
              <Actions Context="Author"><Exec><Command>{System.Security.SecurityElement.Escape(keeperExe)}</Command><Arguments>--swatter-helper</Arguments></Exec></Actions>
            </Task>
            """;
        var file = Path.Combine(Path.GetTempPath(), $"freekeeper-helper-{Guid.NewGuid():N}.xml");
        try
        {
            File.WriteAllText(file, xml, System.Text.Encoding.Unicode);
            var r = Shell.Run(Shell.SystemTool("schtasks.exe"), $"/Create /TN \"{HelperTask}\" /XML \"{file}\" /F", 20_000);
            if (r.ExitCode != 0) throw new InvalidOperationException("Couldn't set up the \"Allow it this time\" helper:\n" + r.Output.Trim());
        }
        finally { try { File.Delete(file); } catch { } }
    }

    public static void RemoveHelperTask() =>
        Shell.Run(Shell.SystemTool("schtasks.exe"), $"/Delete /TN \"{HelperTask}\" /F", 15_000);

    /// <summary>Called by the (unelevated) launch notice: asks the helper to lift the block on <paramref name="exe"/>.</summary>
    public static bool RequestAllow(string exe)
    {
        try
        {
            Directory.CreateDirectory(RequestDir);
            File.WriteAllText(Path.Combine(RequestDir, $"{Guid.NewGuid():N}.allow"), Path.GetFileName(exe));
        }
        catch { return false; }
        var r = Shell.Run(Shell.SystemTool("schtasks.exe"), $"/Run /TN \"{HelperTask}\"", 15_000);
        return r.ExitCode == 0;
    }

    /// <summary>
    /// The elevated helper: lifts each requested Swatter block, waits for that program to start and close again,
    /// then puts the block back. Also re-applies any block left lifted by a crash.
    /// </summary>
    public static void RunHelper()
    {
        var swatted = SwatterBlocks();
        var watching = new Dictionary<string, (DateTime Since, DateTime LastSeen, bool Seen)>(StringComparer.OrdinalIgnoreCase);
        var deadline = DateTime.Now.AddHours(72);

        // Crash recovery: anything the Swatter should be blocking that isn't (and isn't running) gets blocked again.
        foreach (var exe in swatted)
            if (!LaunchBlocker.IsBlocked(exe) && !IsRunning(exe)) { try { LaunchBlocker.Block(exe, swatter: true, log: false); } catch { } }

        while (DateTime.Now < deadline)
        {
            try
            {
                if (Directory.Exists(RequestDir))
                    foreach (var f in Directory.GetFiles(RequestDir, "*.allow"))
                    {
                        string exe = "";
                        try { exe = File.ReadAllText(f).Trim(); File.Delete(f); } catch { }
                        if (exe.Length == 0 || !swatted.Contains(exe)) continue;
                        try { LaunchBlocker.Unblock(exe, log: false); } catch { continue; }
                        ActionLog.Add("Slop Swatter", $"Allowed {exe} this time");
                        watching[exe] = (DateTime.Now, DateTime.Now, false);
                    }
            }
            catch { }

            foreach (var exe in watching.Keys.ToList())
            {
                var (since, last, seen) = watching[exe];
                if (IsRunning(exe)) { watching[exe] = (since, DateTime.Now, true); continue; }
                // Re-block once it has been closed for 15 s, or if it never started within 2 minutes.
                if ((seen && DateTime.Now - last > TimeSpan.FromSeconds(15)) || (!seen && DateTime.Now - since > TimeSpan.FromMinutes(2)))
                {
                    try { LaunchBlocker.Block(exe, swatter: true, log: false); } catch { }
                    watching.Remove(exe);
                }
            }

            if (watching.Count == 0 && (!Directory.Exists(RequestDir) || Directory.GetFiles(RequestDir, "*.allow").Length == 0)) return;
            Thread.Sleep(1000);
        }
    }

    static bool IsRunning(string exe)
    {
        var ps = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe));
        foreach (var p in ps) p.Dispose();
        return ps.Length > 0;
    }

    // ---------- blocked-launch log (shown on the page) ----------

    static string LaunchLog => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FreeKeeper", "swatted-launches.log");

    public static void LogLaunch(string exe, string parent)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LaunchLog)!);
            File.AppendAllText(LaunchLog, $"{DateTime.Now:o}\t{exe}\t{parent}\n");
        }
        catch { }
    }

    /// <summary>Blocked launch attempts per exe in the last 30 days, with the last thing that tried.</summary>
    public static Dictionary<string, (int Count, DateTime Last, string LastParent)> LaunchStats()
    {
        var result = new Dictionary<string, (int, DateTime, string)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(LaunchLog)) return result;
            var cutoff = DateTime.Now.AddDays(-30);
            foreach (var line in File.ReadLines(LaunchLog))
            {
                var p = line.Split('\t');
                if (p.Length < 3 || !DateTime.TryParse(p[0], out var when) || when < cutoff) continue;
                var (c, _, _) = result.GetValueOrDefault(p[1]);
                result[p[1]] = (c + 1, when, p[2]);
            }
        }
        catch { }
        return result;
    }
}
