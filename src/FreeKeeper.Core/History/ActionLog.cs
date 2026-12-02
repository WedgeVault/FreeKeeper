using System.Text.Json;

namespace FreeKeeper.Core.History;

public sealed class HistoryEntry
{
    public DateTime When { get; set; }
    public string Module { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>A .reg file (registry) or .xml file (scheduled task) that can put things back.</summary>
    public string? BackupFile { get; set; }
    /// <summary>Extra restore data, e.g. the scheduled task path for an .xml backup.</summary>
    public string? RestoreHint { get; set; }
}

/// <summary>Append-only record of everything FreeKeeper changed, stored in %ProgramData%\FreeKeeper.</summary>
public static class ActionLog
{
    public static string DataDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FreeKeeper");

    public static string BackupDir => Path.Combine(DataDir, "Backups");
    static string LogFile => Path.Combine(DataDir, "history.jsonl");
    static readonly object Gate = new();

    public static event Action? Changed;
    /// <summary>Test aid: when set, nothing is written to History.</summary>
    public static bool Muted { get; set; }

    public static void Add(string module, string description, string? backupFile = null, string? restoreHint = null)
    {
        if (Muted) return;
        try
        {
            var line = JsonSerializer.Serialize(new HistoryEntry
            {
                When = DateTime.Now, Module = module, Description = description,
                BackupFile = backupFile, RestoreHint = restoreHint,
            });
            lock (Gate)
            {
                Directory.CreateDirectory(DataDir);
                File.AppendAllText(LogFile, line + "\n");
            }
        }
        catch { /* logging must never break an action */ }
        Changed?.Invoke();
    }

    public static List<HistoryEntry> Load()
    {
        var result = new List<HistoryEntry>();
        try
        {
            if (!File.Exists(LogFile)) return result;
            string[] lines;
            lock (Gate) lines = File.ReadAllLines(LogFile);
            for (int i = lines.Length - 1; i >= 0; i--)
            {
                if (lines[i].Length == 0) continue;
                try { if (JsonSerializer.Deserialize<HistoryEntry>(lines[i]) is { } e) result.Add(e); }
                catch { /* skip damaged line */ }
            }
        }
        catch { }
        return result;
    }
}
