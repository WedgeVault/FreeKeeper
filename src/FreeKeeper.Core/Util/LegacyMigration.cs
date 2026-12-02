using FreeKeeper.Core.Blocking;
using FreeKeeper.Core.Cleaning;
using FreeKeeper.Core.History;

namespace FreeKeeper.Core.Util;

/// <summary>
/// Carries everything over from the app's earlier name ("Keeper", versions up to 0.3): data folders,
/// launch blocks, firewall rules and scheduled tasks. Safe to run any number of times.
/// </summary>
public static class LegacyMigration
{
    const string OldName = "Keeper";
    const string OldScheduleTask = @"\Keeper\Scheduled clean";
    const string OldHelperTask = @"\Keeper\Slop Swatter helper";

    /// <summary>Per-user data (settings, cleaning totals, community rules). Needs no admin; run before settings are read.</summary>
    public static void MoveUserData()
    {
        MoveFolder(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        MoveFolder(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    }

    /// <summary>Machine-wide data, blocks and tasks (needs admin). Returns what was carried over; empty when there was nothing.</summary>
    public static List<string> MoveMachineData(string exePath)
    {
        var done = new List<string>();
        if (MoveFolder(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData))) done.Add("history and backups");

        int blocks = LaunchBlocker.Repoint($"\"{exePath}\" --blocked");
        if (blocks > 0) done.Add($"{blocks} launch block{(blocks == 1 ? "" : "s")}");

        int rules = NetBlocker.AdoptRules($"{OldName} block");
        if (rules > 0) done.Add($"{rules} internet block{(rules == 1 ? "" : "s")}");

        if (TaskFolderExists(OldName))
        {
            if (CleanScheduler.Get(OldScheduleTask) is { } schedule)
            {
                CleanScheduler.Set(schedule, exePath);
                DeleteTask(OldScheduleTask);
                done.Add("scheduled clean");
            }
            if (DeleteTask(OldHelperTask) && Swatter.Swatter.Load().Count > 0)
            {
                Swatter.Swatter.EnsureHelperTask(exePath);
                done.Add("Slop Swatter helper");
            }
            DeleteTaskFolder(OldName);
        }

        if (done.Count > 0) ActionLog.Add(AppInfo.Name, "Carried over from Keeper: " + string.Join(", ", done));
        return done;
    }

    /// <summary>Renames parent\Keeper to parent\FreeKeeper (merging if both exist) and fixes stored paths. True when something moved.</summary>
    public static bool MoveFolder(string parent)
    {
        var from = Path.Combine(parent, OldName);
        var to = Path.Combine(parent, AppInfo.Name);
        if (!Directory.Exists(from)) return false;
        try
        {
            if (!Directory.Exists(to)) Directory.Move(from, to);
            else
            {
                foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
                {
                    var dest = Path.Combine(to, Path.GetRelativePath(from, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    if (!File.Exists(dest)) File.Move(file, dest);
                    else if (Path.GetFileName(file).Equals("history.jsonl", StringComparison.OrdinalIgnoreCase))
                        File.WriteAllText(dest, File.ReadAllText(file) + File.ReadAllText(dest)); // older entries first
                }
                Directory.Delete(from, true);
            }
            FixStoredPaths(to, from);
            return true;
        }
        catch { return false; }
    }

    /// <summary>History entries and other JSON files store full paths to backups; point them at the new folder.</summary>
    static void FixStoredPaths(string dir, string oldDir)
    {
        var pairs = new[]
        {
            (oldDir + @"\", dir + @"\"),
            (oldDir.Replace(@"\", @"\\") + @"\\", dir.Replace(@"\", @"\\") + @"\\"),
        };
        foreach (var file in Directory.EnumerateFiles(dir, "*.json*", SearchOption.AllDirectories))
        {
            try
            {
                if (new FileInfo(file).Length > 50_000_000) continue;
                var text = File.ReadAllText(file);
                var fixedText = text;
                foreach (var (a, b) in pairs) fixedText = fixedText.Replace(a, b, StringComparison.OrdinalIgnoreCase);
                if (fixedText != text) File.WriteAllText(file, fixedText);
            }
            catch { }
        }
    }

    static bool TaskFolderExists(string name)
    {
        try
        {
            dynamic svc = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
            svc.Connect();
            svc.GetFolder("\\" + name);
            return true;
        }
        catch { return false; }
    }

    static bool DeleteTask(string task) =>
        Shell.Run(Shell.SystemTool("schtasks.exe"), $"/Delete /TN \"{task}\" /F", 15_000).ExitCode == 0;

    static void DeleteTaskFolder(string name)
    {
        try
        {
            dynamic svc = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
            svc.Connect();
            svc.GetFolder("\\").DeleteFolder(name, 0); // fails harmlessly if something else is still in it
        }
        catch { }
    }
}
