using System.Text.Json;
using FreeKeeper.Core.History;

namespace FreeKeeper.Core.Blocking;

/// <summary>Blocks a program's internet access with a pair of Windows Firewall rules (in + out).</summary>
public static class NetBlocker
{
    static string StoreFile => Path.Combine(ActionLog.DataDir, "netblocks.json");
    static readonly object Gate = new();

    static string RuleName(string path, string dir) => $"FreeKeeper block ({dir}): {path}";

    static dynamic Policy() => Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2")!)!;

    public static void Block(string exePath)
    {
        AddRules(Policy(), exePath);
        lock (Gate)
        {
            var list = List();
            if (!list.Contains(exePath, StringComparer.OrdinalIgnoreCase)) list.Add(exePath);
            Save(list);
        }
        ActionLog.Add("Blocker", $"Blocked internet access for {exePath}");
    }

    /// <summary>Takes over rules made under an earlier rule-name prefix (e.g. "Keeper block"). Returns how many programs moved over.</summary>
    public static int AdoptRules(string oldPrefix)
    {
        int moved = 0;
        try
        {
            dynamic policy = Policy();
            foreach (var path in List())
            {
                bool had = false;
                foreach (var tag in new[] { "out", "in" })
                {
                    var old = $"{oldPrefix} ({tag}): {path}";
                    for (int i = 0; i < 5; i++)
                    {
                        try { policy.Rules.Item(old); } catch { break; }
                        policy.Rules.Remove(old);
                        had = true;
                    }
                }
                if (had) { AddRules(policy, path); moved++; }
            }
        }
        catch { }
        return moved;
    }

    static void AddRules(dynamic policy, string exePath)
    {
        foreach (var (direction, tag) in new[] { (2, "out"), (1, "in") })
        {
            var name = RuleName(exePath, tag);
            try { policy.Rules.Remove(name); } catch { }
            dynamic rule = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FWRule")!)!;
            rule.Name = name;
            rule.Description = "Created by FreeKeeper";
            rule.ApplicationName = exePath;
            rule.Action = 0;          // block
            rule.Direction = direction;
            rule.Profiles = 0x7FFFFFFF; // all
            rule.Grouping = "FreeKeeper";
            rule.Enabled = true;
            policy.Rules.Add(rule);
        }
    }

    public static void Unblock(string exePath)
    {
        dynamic policy = Policy();
        foreach (var tag in new[] { "out", "in" })
        {
            // Remove every copy with this name.
            for (int i = 0; i < 5; i++)
            {
                try { policy.Rules.Item(RuleName(exePath, tag)); } catch { break; }
                policy.Rules.Remove(RuleName(exePath, tag));
            }
        }
        lock (Gate)
        {
            var list = List();
            list.RemoveAll(p => p.Equals(exePath, StringComparison.OrdinalIgnoreCase));
            Save(list);
        }
        ActionLog.Add("Blocker", $"Restored internet access for {exePath}");
    }

    public static List<string> List()
    {
        try { return File.Exists(StoreFile) ? JsonSerializer.Deserialize<List<string>>(File.ReadAllText(StoreFile)) ?? [] : []; }
        catch { return []; }
    }

    public static bool IsBlocked(string exePath) => List().Contains(exePath, StringComparer.OrdinalIgnoreCase);

    /// <summary>True when both firewall rules still exist and are switched on (something else may have removed them).</summary>
    public static bool IsActive(string exePath)
    {
        try
        {
            dynamic policy = Policy();
            foreach (var tag in new[] { "out", "in" })
            {
                dynamic rule = policy.Rules.Item(RuleName(exePath, tag));
                if (!(bool)rule.Enabled) return false;
            }
            return true;
        }
        catch { return false; }
    }

    /// <summary>Every program in a folder (and its subfolders).</summary>
    public static List<string> ProgramsIn(string folder) =>
        Directory.EnumerateFiles(folder, "*.exe", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                 .Take(500).ToList();

    static void Save(List<string> list)
    {
        Directory.CreateDirectory(ActionLog.DataDir);
        File.WriteAllText(StoreFile, JsonSerializer.Serialize(list));
    }
}
