using System.IO.Compression;
using System.IO.Enumeration;
using System.Text;
using System.Text.Json;
using FreeKeeper.Core.History;
using FreeKeeper.Core.Reg;
using FreeKeeper.Core.Util;

namespace FreeKeeper.Core.Monitor;

public sealed class FileChange
{
    public required string Path { get; init; }
    public bool IsDir { get; init; }
    /// <summary>"Added", "Changed" or "Removed".</summary>
    public required string Kind { get; init; }
    public long Size { get; init; }
    public int Files { get; init; }
    /// <summary>Caches, logs, temp files — probably not the installer's doing. Unticked by default.</summary>
    public bool Noise { get; init; }
}

public sealed class RegItem
{
    public required string KeyPath { get; init; }
    public string? ValueName { get; init; }
    public required string Kind { get; init; }
    public bool Noise { get; init; }
    public string Detail { get; init; } = "";
}

/// <summary>What one installer did: the "trace" FreeKeeper keeps so the program can be removed completely later.</summary>
public sealed class InstallTrace
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTime Started { get; set; }
    public DateTime Finished { get; set; }
    public List<FileChange> Files { get; set; } = [];
    public List<RegItem> Registry { get; set; } = [];
    /// <summary>A .reg file that takes every registry change back (made when the trace was recorded).</summary>
    public string? UndoReg { get; set; }
    public bool Removed { get; set; }

    public long AddedBytes => Files.Where(f => f.Kind == "Added").Sum(f => f.Size);
}

public sealed class MonitorProgress
{
    public volatile string Stage = "";
    public long Items;
}

/// <summary>
/// Install Monitor: snapshot files + registry, run an installer, snapshot again, keep the difference.
/// Later, "Remove everything it added" recycles the files and deletes the registry keys/values it created.
/// </summary>
public static class InstallMonitor
{
    public static string Folder => Path.Combine(ActionLog.DataDir, "Monitor");
    static string ActiveFile => Path.Combine(Folder, "active.json");

    public sealed class ActiveSession
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public DateTime Started { get; set; }
    }

    static readonly string[] RegRoots =
    [
        @"HKEY_LOCAL_MACHINE\SOFTWARE",
        @"HKEY_CURRENT_USER\Software",
        @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services",
    ];

    // ---------- session ----------

    public static ActiveSession? Active()
    {
        try { return File.Exists(ActiveFile) ? JsonSerializer.Deserialize<ActiveSession>(File.ReadAllText(ActiveFile)) : null; }
        catch { return null; }
    }

    /// <summary>Takes the "before" snapshots. Run the installer afterwards, then call Finish.</summary>
    public static ActiveSession Start(string name, MonitorProgress progress, CancellationToken ct)
    {
        var s = new ActiveSession { Id = $"{DateTime.Now:yyyyMMdd-HHmmss}", Name = name.Trim().Length > 0 ? name.Trim() : "Install", Started = DateTime.Now };
        var dir = Path.Combine(Folder, s.Id);
        Directory.CreateDirectory(dir);
        try
        {
            progress.Stage = "Recording files…";
            WriteFileSnapshot(Path.Combine(dir, "files-before.kfs"), progress, ct);
            progress.Stage = "Recording the registry…";
            RegSnapshot.Take(s.Name + " (before)", RegRoots, new SnapProgress(), ct, Path.Combine(dir, "reg-before.ksnap"));
        }
        catch
        {
            try { Directory.Delete(dir, true); } catch { }
            throw;
        }
        File.WriteAllText(ActiveFile, JsonSerializer.Serialize(s));
        return s;
    }

    public static void Cancel()
    {
        if (Active() is { } s) { try { Directory.Delete(Path.Combine(Folder, s.Id), true); } catch { } }
        try { File.Delete(ActiveFile); } catch { }
    }

    /// <summary>Takes the "after" snapshots, works out the difference and saves it as a trace.</summary>
    public static InstallTrace Finish(MonitorProgress progress, CancellationToken ct)
    {
        var s = Active() ?? throw new InvalidOperationException("No install is being watched.");
        var dir = Path.Combine(Folder, s.Id);
        progress.Stage = "Recording files…";
        WriteFileSnapshot(Path.Combine(dir, "files-after.kfs"), progress, ct);
        progress.Stage = "Recording the registry…";
        RegSnapshot.Take(s.Name + " (after)", RegRoots, new SnapProgress(), ct, Path.Combine(dir, "reg-after.ksnap"));

        progress.Stage = "Comparing…";
        var trace = new InstallTrace { Id = s.Id, Name = s.Name, Started = s.Started, Finished = DateTime.Now };
        trace.Files = CompareFiles(Path.Combine(dir, "files-before.kfs"), Path.Combine(dir, "files-after.kfs"), ct);
        var changes = RegSnapshot.Compare(Path.Combine(dir, "reg-before.ksnap"), Path.Combine(dir, "reg-after.ksnap"), ct);
        trace.Registry = changes.Where(c => !c.Nested).Select(c => new RegItem
        {
            KeyPath = c.KeyPath, ValueName = c.ValueName, Noise = RegSnapshot.IsNoise(c),
            Kind = c.Kind switch
            {
                ChangeKind.KeyAdded => "Key added", ChangeKind.KeyRemoved => "Key removed", ChangeKind.ValueAdded => "Value added",
                ChangeKind.ValueRemoved => "Value removed", _ => "Value changed",
            },
            Detail = c.Kind is ChangeKind.KeyAdded or ChangeKind.KeyRemoved ? $"{c.KeyValues?.Count ?? 0} values"
                : c.Kind == ChangeKind.ValueChanged ? $"{RegSnapshot.Describe(c.Old)} → {RegSnapshot.Describe(c.New)}" : RegSnapshot.Describe(c.New ?? c.Old),
        }).ToList();
        var (undo, _) = RegSnapshot.UndoReg(changes.Where(c => !RegSnapshot.IsNoise(c)));
        var undoFile = Path.Combine(dir, "undo.reg");
        File.WriteAllText(undoFile, undo, new UnicodeEncoding(false, true));
        trace.UndoReg = undoFile;

        foreach (var f in new[] { "files-before.kfs", "files-after.kfs", "reg-before.ksnap", "reg-after.ksnap", "reg-before.ksnap.info", "reg-after.ksnap.info" })
            try { File.Delete(Path.Combine(dir, f)); } catch { }
        Save(trace);
        try { File.Delete(ActiveFile); } catch { }
        ActionLog.Add("Install Monitor", $"Recorded what \"{trace.Name}\" installed: {trace.Files.Count(f => f.Kind == "Added" && !f.Noise)} new files/folders, {trace.Registry.Count(r => !r.Noise)} registry changes");
        return trace;
    }

    // ---------- traces ----------

    public static void Save(InstallTrace t)
    {
        var dir = Path.Combine(Folder, t.Id);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "trace.json"), JsonSerializer.Serialize(t));
    }

    public static List<InstallTrace> List()
    {
        var list = new List<InstallTrace>();
        if (!Directory.Exists(Folder)) return list;
        foreach (var f in Directory.EnumerateFiles(Folder, "trace.json", SearchOption.AllDirectories))
        {
            try { if (JsonSerializer.Deserialize<InstallTrace>(File.ReadAllText(f)) is { } t) list.Add(t); } catch { }
        }
        return list.OrderByDescending(t => t.Started).ToList();
    }

    public static void Delete(InstallTrace t)
    {
        try { Directory.Delete(Path.Combine(Folder, t.Id), true); } catch { }
    }

    public sealed record RemoveResult(int Recycled, int RegRemoved, int Failed, string? Backup);

    /// <summary>
    /// Removes what an install added: chosen files/folders go to the Recycle Bin, chosen added registry keys and values
    /// are deleted (backed up to a .reg first). Changed or removed items are left alone — putting them back could undo
    /// other programs' settings.
    /// </summary>
    public static RemoveResult RemoveAdded(InstallTrace t, IEnumerable<FileChange> files, IEnumerable<RegItem> reg)
    {
        int recycled = 0, regRemoved = 0, failed = 0;
        var paths = files.Where(f => f.Kind == "Added" && (File.Exists(f.Path) || Directory.Exists(f.Path)))
            .Where(f => !SafePaths.IsProtected(f.Path)).Select(f => f.Path).ToList();
        foreach (var p in paths)
        {
            if (Shell.Recycle([p])) recycled++;
            else failed++;
        }

        var items = reg.Where(r => r.Kind is "Key added" or "Value added").ToList();
        string? backup = null;
        if (items.Count > 0)
        {
            var file = new RegFile();
            file.Comment($"FreeKeeper: registry entries added by \"{t.Name}\", saved before removing them.");
            foreach (var r in items)
            {
                if (r.ValueName == null) file.AddKeyTree(r.KeyPath);
                else file.AddValue(r.KeyPath, r.ValueName);
            }
            backup = file.SaveBackup($"Install Monitor {t.Name}");
            foreach (var r in items.OrderByDescending(r => r.KeyPath.Length))
            {
                try
                {
                    if (r.ValueName == null)
                    {
                        if (RegPath.IsProtectedKey(r.KeyPath)) { failed++; continue; }
                        using var parent = RegPath.Open(RegPath.Parent(r.KeyPath), writable: true);
                        if (parent == null) continue;
                        parent.DeleteSubKeyTree(RegPath.Leaf(r.KeyPath), throwOnMissingSubKey: false);
                    }
                    else
                    {
                        using var key = RegPath.Open(r.KeyPath, writable: true);
                        if (key == null) continue;
                        key.DeleteValue(r.ValueName, throwOnMissingValue: false);
                    }
                    regRemoved++;
                }
                catch { failed++; }
            }
        }

        t.Removed = true;
        Save(t);
        ActionLog.Add("Install Monitor", $"Removed what \"{t.Name}\" added: {recycled} files/folders to the Recycle Bin, {regRemoved} registry entries", backup);
        return new RemoveResult(recycled, regRemoved, failed, backup);
    }

    // ---------- file snapshots ----------

    /// <summary>The places installers write to. System32 is only looked at one level deep (plus drivers and tasks).</summary>
    public static List<(string Path, bool Recurse)> FileRoots()
    {
        string Sf(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        var profile = Sf(Environment.SpecialFolder.UserProfile);
        var sys = Environment.SystemDirectory;
        var win = Sf(Environment.SpecialFolder.Windows);
        var list = new List<(string, bool)>
        {
            (Sf(Environment.SpecialFolder.ProgramFiles), true),
            (Sf(Environment.SpecialFolder.ProgramFilesX86), true),
            (Sf(Environment.SpecialFolder.CommonApplicationData), true),
            (Sf(Environment.SpecialFolder.ApplicationData), true),
            (Sf(Environment.SpecialFolder.LocalApplicationData), true),
            (Path.Combine(profile, "AppData", "LocalLow"), true),
            (Sf(Environment.SpecialFolder.Desktop), false),
            (Sf(Environment.SpecialFolder.CommonDesktopDirectory), false),
            (Sf(Environment.SpecialFolder.MyDocuments), false),
            (sys, false),
            (Path.Combine(sys, "drivers"), true),
            (Path.Combine(sys, "Tasks"), true),
            (Path.Combine(win, "SysWOW64"), false),
            (Path.Combine(win, "Fonts"), false),
        };
        return list.Where(r => r.Item1.Length > 0).DistinctBy(r => r.Item1, StringComparer.OrdinalIgnoreCase).ToList();
    }

    static readonly HashSet<string> SkipDirNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Cache", "Code Cache", "GPUCache", "CacheStorage", "ScriptCache", "ShaderCache", "GrShaderCache", "DawnCache", "DawnGraphiteCache",
        "DawnWebGPUCache", "GraphiteDawnCache", "INetCache", "INetCookies", "WebCache", "Temp", "D3DSCache", "CrashDumps", "WER",
        "Windows Defender", "Windows Defender Advanced Threat Protection", "Packages", "WinGet", "NVIDIA Corporation\\NV_Cache",
    };

    static bool SkipDir(string fullPath, string name)
    {
        if (SkipDirNames.Contains(name)) return true;
        return fullPath.Equals(ActionLog.DataDir, StringComparison.OrdinalIgnoreCase)
            || fullPath.EndsWith(@"\Microsoft\Search", StringComparison.OrdinalIgnoreCase)
            || fullPath.EndsWith(@"\Microsoft\Windows\Explorer", StringComparison.OrdinalIgnoreCase)
            || fullPath.EndsWith(@"\Microsoft\Diagnosis", StringComparison.OrdinalIgnoreCase);
    }

    static readonly string[] NoiseParts = [@"\Logs\", @"\Log\", @"\Microsoft\Windows\Recent\", @"\Microsoft\Edge\", @"\Google\Chrome\", @"\Mozilla\",
        @"\Microsoft\Windows\Notifications\", @"\Microsoft\Windows\Caches\", @"\USOShared\", @"\USOPrivate\", @"\SoftwareDistribution\", @"\Microsoft\OneDrive\"];
    static readonly string[] NoiseExt = [".log", ".tmp", ".etl", ".lock", ".pf", ".dmp", ".evtx", "-journal", ".ldb", ".db-wal", ".db-shm"];

    public static bool IsNoisePath(string path) =>
        NoiseParts.Any(n => path.Contains(n, StringComparison.OrdinalIgnoreCase)) || NoiseExt.Any(e => path.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    readonly record struct Entry(string Path, long Size, long Ticks, bool IsDir);

    public static void WriteFileSnapshot(string file, MonitorProgress progress, CancellationToken ct, List<(string Path, bool Recurse)>? roots = null)
    {
        var all = new List<Entry>(400_000);
        foreach (var (root, recurse) in roots ?? FileRoots())
        {
            if (!Directory.Exists(root)) continue;
            var opts = new EnumerationOptions
            {
                RecurseSubdirectories = recurse, IgnoreInaccessible = true, ReturnSpecialDirectories = false,
                AttributesToSkip = FileAttributes.ReparsePoint,
            };
            var e = new FileSystemEnumerable<Entry>(root,
                (ref FileSystemEntry x) => new Entry(x.ToFullPath(), x.IsDirectory ? 0 : x.Length, x.LastWriteTimeUtc.UtcTicks, x.IsDirectory), opts)
            {
                ShouldRecursePredicate = (ref FileSystemEntry x) => !SkipDir(x.ToFullPath(), x.FileName.ToString()),
                ShouldIncludePredicate = (ref FileSystemEntry x) => !(x.IsDirectory && SkipDir(x.ToFullPath(), x.FileName.ToString())),
            };
            try
            {
                foreach (var entry in e)
                {
                    all.Add(entry);
                    if ((all.Count & 4095) == 0) { ct.ThrowIfCancellationRequested(); progress.Items = all.Count; }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { /* root unreadable */ }
        }
        all.Sort((a, b) => string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase));
        progress.Items = all.Count;

        using var fs = File.Create(file);
        using var gz = new GZipStream(fs, CompressionLevel.Fastest);
        using var w = new BinaryWriter(gz, Encoding.UTF8);
        w.Write("KFS1");
        w.Write(all.Count);
        string? prev = null;
        foreach (var x in all)
        {
            if (prev != null && string.Equals(prev, x.Path, StringComparison.OrdinalIgnoreCase)) continue;
            prev = x.Path;
            w.Write(x.Path); w.Write(x.Size); w.Write(x.Ticks); w.Write(x.IsDir);
        }
        w.Write("");
    }

    static IEnumerable<Entry> ReadFileSnapshot(string file)
    {
        using var fs = File.OpenRead(file);
        using var gz = new GZipStream(fs, CompressionMode.Decompress);
        using var r = new BinaryReader(gz, Encoding.UTF8);
        if (r.ReadString() != "KFS1") yield break;
        r.ReadInt32();
        while (true)
        {
            var path = r.ReadString();
            if (path.Length == 0) yield break;
            yield return new Entry(path, r.ReadInt64(), r.ReadInt64(), r.ReadBoolean());
        }
    }

    /// <summary>Merge-joins two sorted file lists. New folders are reported once (with their size), not file by file.</summary>
    public static List<FileChange> CompareFiles(string before, string after, CancellationToken ct)
    {
        var result = new List<FileChange>();
        using var a = ReadFileSnapshot(before).GetEnumerator();
        using var b = ReadFileSnapshot(after).GetEnumerator();
        bool ha = a.MoveNext(), hb = b.MoveNext();
        FileChange? openDir = null; // the added folder we're currently inside
        int openIdx = -1;
        long dirSize = 0; int dirFiles = 0;
        int n = 0;

        void CloseDir()
        {
            if (openDir == null) return;
            result[openIdx] = new FileChange { Path = openDir.Path, IsDir = true, Kind = "Added", Size = dirSize, Files = dirFiles, Noise = openDir.Noise };
            openDir = null;
        }

        while (ha || hb)
        {
            if ((++n & 8191) == 0) ct.ThrowIfCancellationRequested();
            int cmp = !ha ? 1 : !hb ? -1 : string.Compare(a.Current.Path, b.Current.Path, StringComparison.OrdinalIgnoreCase);
            if (cmp == 0)
            {
                var x = a.Current; var y = b.Current;
                if (!y.IsDir && (x.Size != y.Size || x.Ticks != y.Ticks))
                    result.Add(new FileChange { Path = y.Path, Kind = "Changed", Size = y.Size, Noise = IsNoisePath(y.Path) });
                ha = a.MoveNext(); hb = b.MoveNext();
            }
            else if (cmp > 0) // only in "after": added
            {
                var y = b.Current;
                if (openDir != null && y.Path.StartsWith(openDir.Path + "\\", StringComparison.OrdinalIgnoreCase))
                {
                    if (!y.IsDir) { dirSize += y.Size; dirFiles++; }
                }
                else
                {
                    CloseDir();
                    var fc = new FileChange { Path = y.Path, IsDir = y.IsDir, Kind = "Added", Size = y.Size, Files = y.IsDir ? 0 : 1, Noise = IsNoisePath(y.Path + (y.IsDir ? "\\" : "")) };
                    result.Add(fc);
                    if (y.IsDir) { openDir = fc; openIdx = result.Count - 1; dirSize = 0; dirFiles = 0; }
                }
                hb = b.MoveNext();
            }
            else // only in "before": removed
            {
                var x = a.Current;
                CloseDir();
                if (!x.IsDir) result.Add(new FileChange { Path = x.Path, Kind = "Removed", Size = x.Size, Noise = IsNoisePath(x.Path) });
                ha = a.MoveNext();
            }
        }
        CloseDir();
        return result;
    }
}
