using System.Diagnostics;
using FreeKeeper.Core.History;
using FreeKeeper.Core.Util;
using Microsoft.Win32;

namespace FreeKeeper.Core.Startup;

public enum StartupKind { Registry, Folder, Task }

public sealed class StartupEntry
{
    public StartupKind Kind { get; init; }
    public string Name { get; init; } = "";
    public string Command { get; init; } = "";
    public string Location { get; init; } = "";
    public string Trigger { get; init; } = "At log on";
    public bool Enabled { get; set; }
    public string? FilePath { get; init; }
    public string Publisher { get; init; } = "";
    public string Description { get; init; } = "";

    // Registry Run value
    public RegistryHive Hive { get; init; }
    public RegistryView View { get; init; }
    public string? KeyPath { get; init; }
    public string? ApprovedKey { get; init; }
    // Startup folder file
    public string? FolderFile { get; init; }
    // Scheduled task
    public string? TaskPath { get; init; }
}

/// <summary>
/// Run keys, Startup folders and Scheduled Tasks. Enable/disable for Run keys and folders uses the same
/// StartupApproved flags as Task Manager, so the two always agree.
/// </summary>
public static class StartupManager
{
    const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    const string ApprovedBase = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    public static List<StartupEntry> LoadAll(bool includeMicrosoftTasks)
    {
        var list = new List<StartupEntry>();
        LoadRun(list, RegistryHive.CurrentUser, RegistryView.Registry64, "Run", "Current user");
        LoadRun(list, RegistryHive.LocalMachine, RegistryView.Registry64, "Run", "All users");
        LoadRun(list, RegistryHive.LocalMachine, RegistryView.Registry32, "Run32", "All users (32-bit)");
        LoadFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.Startup), RegistryHive.CurrentUser, "Startup folder (you)");
        LoadFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), RegistryHive.LocalMachine, "Startup folder (all users)");
        try { LoadTasks(list, includeMicrosoftTasks); } catch { /* Task Scheduler unavailable */ }
        return list;
    }

    // ---------- Registry ----------

    static void LoadRun(List<StartupEntry> list, RegistryHive hive, RegistryView view, string approvedName, string scope)
    {
        using var bk = RegistryKey.OpenBaseKey(hive, view);
        using var run = bk.OpenSubKey(RunKey);
        if (run == null) return;
        using var approvedBk = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var approved = approvedBk.OpenSubKey(ApprovedBase + approvedName);
        foreach (var name in run.GetValueNames())
        {
            if (name.Length == 0) continue;
            var cmd = run.GetValue(name)?.ToString() ?? "";
            var file = CommandLine.ResolveExecutable(cmd);
            var (pub, desc) = VersionInfo(file);
            list.Add(new StartupEntry
            {
                Kind = StartupKind.Registry, Name = name, Command = cmd, Location = $"{(hive == RegistryHive.CurrentUser ? "HKCU" : "HKLM")} Run · {scope}",
                Enabled = IsApproved(approved, name), FilePath = file, Publisher = pub, Description = desc,
                Hive = hive, View = view, KeyPath = RunKey, ApprovedKey = ApprovedBase + approvedName,
            });
        }
    }

    static void LoadFolder(List<StartupEntry> list, string folder, RegistryHive hive, string scope)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
        using var bk = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var approved = bk.OpenSubKey(ApprovedBase + "StartupFolder");
        foreach (var f in Directory.EnumerateFiles(folder))
        {
            var fileName = Path.GetFileName(f);
            if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
            string cmd = f, target = f;
            if (f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && ResolveShortcut(f) is { } t)
            {
                target = t.Target;
                cmd = string.IsNullOrEmpty(t.Args) ? t.Target : $"\"{t.Target}\" {t.Args}";
            }
            var (pub, desc) = VersionInfo(File.Exists(target) ? target : null);
            list.Add(new StartupEntry
            {
                Kind = StartupKind.Folder, Name = Path.GetFileNameWithoutExtension(f), Command = cmd, Location = scope,
                Enabled = IsApproved(approved, fileName), FilePath = File.Exists(target) ? target : null,
                Publisher = pub, Description = desc, Hive = hive, FolderFile = f, ApprovedKey = ApprovedBase + "StartupFolder",
            });
        }
    }

    static bool IsApproved(RegistryKey? approved, string valueName) =>
        approved?.GetValue(valueName) is not byte[] b || b.Length == 0 || (b[0] & 1) == 0;

    static (string Target, string Args)? ResolveShortcut(string lnk)
    {
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            dynamic sc = shell.CreateShortcut(lnk);
            string target = sc.TargetPath, args = sc.Arguments;
            return string.IsNullOrEmpty(target) ? null : (target, args);
        }
        catch { return null; }
    }

    static (string Publisher, string Description) VersionInfo(string? file)
    {
        if (file == null) return ("", "");
        try
        {
            var vi = FileVersionInfo.GetVersionInfo(file);
            return (vi.CompanyName?.Trim() ?? "", vi.FileDescription?.Trim() ?? "");
        }
        catch { return ("", ""); }
    }

    // ---------- Scheduled tasks ----------

    static readonly Dictionary<int, string> TriggerNames = new()
    {
        [0] = "On an event", [1] = "One time", [2] = "Daily", [3] = "Weekly", [4] = "Monthly", [5] = "Monthly",
        [6] = "When idle", [7] = "When created", [8] = "At startup", [9] = "At log on", [11] = "On session change",
    };

    static dynamic TaskService()
    {
        dynamic svc = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
        svc.Connect();
        return svc;
    }

    static void LoadTasks(List<StartupEntry> list, bool includeMicrosoft)
    {
        dynamic svc = TaskService();
        Walk(svc.GetFolder("\\"));

        void Walk(dynamic folder)
        {
            string path = folder.Path;
            if (!includeMicrosoft && path.StartsWith("\\Microsoft", StringComparison.OrdinalIgnoreCase)) return;
            dynamic tasks = folder.GetTasks(1); // include hidden
            int n = tasks.Count;
            for (int i = 1; i <= n; i++)
            {
                try { AddTask(list, tasks[i]); } catch { /* access denied */ }
            }
            dynamic subs = folder.GetFolders(0);
            int m = subs.Count;
            for (int i = 1; i <= m; i++)
            {
                try { Walk(subs[i]); } catch { }
            }
        }
    }

    static void AddTask(List<StartupEntry> list, dynamic t)
    {
        string name = t.Name, path = t.Path;
        bool enabled = t.Enabled;
        dynamic def = t.Definition;
        string cmd = "", file = "";
        dynamic actions = def.Actions;
        int ac = actions.Count;
        for (int i = 1; i <= ac; i++)
        {
            dynamic a = actions[i];
            if ((int)a.Type != 0) continue; // exec actions only
            file = Environment.ExpandEnvironmentVariables(((string)a.Path ?? "").Trim('"'));
            string args = a.Arguments ?? "";
            cmd = string.IsNullOrEmpty(args) ? file : $"\"{file}\" {args}";
            break;
        }
        if (cmd.Length == 0) cmd = "(COM handler)";

        var triggers = new List<string>();
        dynamic trs = def.Triggers;
        int tc = trs.Count;
        for (int i = 1; i <= tc; i++)
        {
            int type = trs[i].Type;
            if (TriggerNames.TryGetValue(type, out var tn) && !triggers.Contains(tn)) triggers.Add(tn);
        }

        var resolved = file.Length > 0 ? CommandLine.ResolveExecutable(file.Contains(' ') ? $"\"{file}\"" : file) : null;
        var (pub, desc) = VersionInfo(resolved);
        string author = "";
        try { author = def.RegistrationInfo.Author ?? ""; } catch { }

        list.Add(new StartupEntry
        {
            Kind = StartupKind.Task, Name = name, Command = cmd, Location = "Task Scheduler " + Parent(path),
            Trigger = triggers.Count == 0 ? "On demand" : string.Join(", ", triggers), Enabled = enabled,
            FilePath = resolved, Publisher = pub.Length > 0 ? pub : author, Description = desc, TaskPath = path,
        });
    }

    // ---------- Actions ----------

    public static void SetEnabled(StartupEntry e, bool enabled)
    {
        switch (e.Kind)
        {
            case StartupKind.Registry:
            case StartupKind.Folder:
            {
                var valueName = e.Kind == StartupKind.Folder ? Path.GetFileName(e.FolderFile!) : e.Name;
                using var bk = RegistryKey.OpenBaseKey(e.Hive, RegistryView.Registry64);
                using var k = bk.CreateSubKey(e.ApprovedKey!, writable: true);
                var data = new byte[12];
                data[0] = enabled ? (byte)0x02 : (byte)0x03;
                if (!enabled) BitConverter.GetBytes(DateTime.Now.ToFileTime()).CopyTo(data, 4);
                k.SetValue(valueName, data, RegistryValueKind.Binary);
                break;
            }
            case StartupKind.Task:
            {
                dynamic svc = TaskService();
                dynamic task = svc.GetFolder(Parent(e.TaskPath!)).GetTask(Path.GetFileName(e.TaskPath!));
                task.Enabled = enabled;
                break;
            }
        }
        e.Enabled = enabled;
        ActionLog.Add("Startup", $"{(enabled ? "Enabled" : "Disabled")} startup item {e.Name}");
    }

    public static void Delete(StartupEntry e)
    {
        switch (e.Kind)
        {
            case StartupKind.Registry:
            {
                var backup = RegBackup.ExportKey(RegBackup.ToRegPath(e.Hive, e.View, e.KeyPath!), $"Run key before removing {e.Name}")
                             ?? throw new InvalidOperationException("Couldn't back up the Run key, so nothing was removed.");
                using (var bk = RegistryKey.OpenBaseKey(e.Hive, e.View))
                using (var k = bk.OpenSubKey(e.KeyPath!, writable: true))
                    k?.DeleteValue(e.Name, throwOnMissingValue: false);
                using (var bk = RegistryKey.OpenBaseKey(e.Hive, RegistryView.Registry64))
                using (var k = bk.OpenSubKey(e.ApprovedKey!, writable: true))
                    k?.DeleteValue(e.Name, throwOnMissingValue: false);
                ActionLog.Add("Startup", $"Removed startup entry {e.Name}", backup);
                break;
            }
            case StartupKind.Folder:
                if (!Shell.Recycle([e.FolderFile!])) throw new IOException("Couldn't move the shortcut to the Recycle Bin.");
                ActionLog.Add("Startup", $"Sent startup shortcut {Path.GetFileName(e.FolderFile)} to the Recycle Bin");
                break;
            case StartupKind.Task:
            {
                dynamic svc = TaskService();
                dynamic folder = svc.GetFolder(Parent(e.TaskPath!));
                dynamic task = folder.GetTask(Path.GetFileName(e.TaskPath!));
                string xml = task.Xml;
                Directory.CreateDirectory(ActionLog.BackupDir);
                var backup = Path.Combine(ActionLog.BackupDir, $"{DateTime.Now:yyyyMMdd-HHmmss-fff} Task {RegBackup.Sanitize(e.Name)}.xml");
                File.WriteAllText(backup, xml, System.Text.Encoding.Unicode);
                folder.DeleteTask(Path.GetFileName(e.TaskPath!), 0);
                ActionLog.Add("Startup", $"Deleted scheduled task {e.TaskPath}", backup, e.TaskPath);
                break;
            }
        }
    }

    public static bool RestoreTask(string xmlFile, string taskPath) =>
        Shell.Run(Shell.SystemTool("schtasks.exe"), $"/create /xml \"{xmlFile}\" /tn \"{taskPath}\" /f").ExitCode == 0;

    static string Parent(string taskPath)
    {
        int i = taskPath.LastIndexOf('\\');
        return i <= 0 ? "\\" : taskPath[..i];
    }
}
