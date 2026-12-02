using System.IO.Compression;
using System.Text;
using FreeKeeper.Core.History;
using Microsoft.Win32;

namespace FreeKeeper.Core.Reg;

public sealed class SnapshotInfo
{
    public required string File { get; init; }
    public required string Name { get; init; }
    public DateTime Taken { get; init; }
    public string[] Roots { get; init; } = [];
    public long Keys { get; init; }
    public long Values { get; init; }
    public long Bytes { get; init; }
}

public enum ChangeKind { KeyAdded, KeyRemoved, ValueAdded, ValueRemoved, ValueChanged }

public sealed record SnapValue(string Name, int Type, int Length, byte[]? Data, ulong Hash);

public sealed class RegChange
{
    public required ChangeKind Kind { get; init; }
    public required string KeyPath { get; init; }
    public string? ValueName { get; init; }
    public SnapValue? Old { get; init; }
    public SnapValue? New { get; init; }
    /// <summary>For added/removed keys: the values the key held.</summary>
    public List<SnapValue>? KeyValues { get; init; }
    /// <summary>Inside a key that was itself added/removed (so the parent change already covers it).</summary>
    public bool Nested { get; init; }
}

public sealed class SnapProgress
{
    public long Keys;
    public volatile string Current = "";
}

/// <summary>
/// Registry snapshots: walk chosen keys in sorted order and store every value (small values in full, big ones as a
/// fingerprint) in a compressed file. Because both sides are sorted, comparing two snapshots is a single streaming pass.
/// </summary>
public static class RegSnapshot
{
    const string Magic = "KSNAP1";
    const int InlineLimit = 4096;
    public static string Folder => Path.Combine(ActionLog.DataDir, "Snapshots");

    public static readonly (string Path, string Label, bool DefaultOn)[] RootChoices =
    [
        (@"HKEY_LOCAL_MACHINE\SOFTWARE", "Machine software (HKLM\\SOFTWARE)", true),
        (@"HKEY_CURRENT_USER", "Your settings (HKCU)", true),
        (@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet", "Services and system (HKLM\\SYSTEM)", true),
    ];

    // ---------- taking ----------

    public static SnapshotInfo Take(string name, IEnumerable<string> roots, SnapProgress progress, CancellationToken ct, string? file = null)
    {
        var sorted = roots.Distinct(StringComparer.OrdinalIgnoreCase).Order(Comparer<string>.Create(ComparePath)).ToList();
        // Drop roots nested in another root.
        sorted = sorted.Where(r => !sorted.Any(o => o != r && r.StartsWith(o + "\\", StringComparison.OrdinalIgnoreCase))).ToList();

        Directory.CreateDirectory(Folder);
        file ??= Path.Combine(Folder, $"{DateTime.Now:yyyyMMdd-HHmmss} {RegBackup.Sanitize(name)}.ksnap");
        long keys = 0, values = 0;
        var taken = DateTime.Now;
        var tmp = file + ".part";
        using (var fs = File.Create(tmp))
        {
            using var gz = new GZipStream(fs, CompressionLevel.Fastest);
            using var w = new BinaryWriter(gz, Encoding.UTF8);
            w.Write(Magic);
            w.Write(name);
            w.Write(taken.Ticks);
            w.Write(sorted.Count);
            foreach (var r in sorted) w.Write(r);

            foreach (var root in sorted)
            {
                using var key = RegPath.Open(root);
                if (key != null) Walk(key, root, w, progress, ct, ref keys, ref values, 0);
            }
            w.Write((byte)0);
        }
        // Counts go in a small side file so listing snapshots doesn't need to decompress them.
        File.Move(tmp, file, overwrite: true);
        File.WriteAllText(file + ".info", $"{keys}\n{values}");
        return new SnapshotInfo { File = file, Name = name, Taken = taken, Roots = sorted.ToArray(), Keys = keys, Values = values, Bytes = new FileInfo(file).Length };
    }

    static void Walk(RegistryKey key, string path, BinaryWriter w, SnapProgress progress, CancellationToken ct, ref long keys, ref long values, int depth)
    {
        if (depth > 200) return;
        if ((++keys & 1023) == 0) { ct.ThrowIfCancellationRequested(); progress.Current = path; }
        Interlocked.Increment(ref progress.Keys);

        var names = RegFile.SafeValueNames(key);
        var vals = new List<(string, RegRaw.Raw)>(names.Length);
        foreach (var n in names)
            if (RegRaw.Read(key, n) is { } raw) vals.Add((n, raw));

        w.Write((byte)1);
        w.Write(path);
        w.Write(vals.Count);
        foreach (var (n, raw) in vals)
        {
            values++;
            w.Write(n);
            w.Write(raw.Type);
            w.Write(raw.Data.Length);
            if (raw.Data.Length <= InlineLimit) { w.Write((byte)1); w.Write(raw.Data); }
            else { w.Write((byte)0); w.Write(Fnv(raw.Data)); }
        }

        foreach (var sub in RegFile.SafeSubKeyNames(key))
        {
            RegistryKey? child;
            try { child = key.OpenSubKey(sub); } catch { continue; }
            if (child == null) continue;
            using (child) Walk(child, path + "\\" + sub, w, progress, ct, ref keys, ref values, depth + 1);
        }
    }

    // ---------- listing ----------

    public static List<SnapshotInfo> List()
    {
        var list = new List<SnapshotInfo>();
        if (!Directory.Exists(Folder)) return list;
        foreach (var f in Directory.GetFiles(Folder, "*.ksnap"))
        {
            try
            {
                using var r = Open(f, out var name, out var taken, out var roots);
                long keys = 0, values = 0;
                if (File.Exists(f + ".info") && File.ReadAllLines(f + ".info") is { Length: >= 2 } info)
                {
                    long.TryParse(info[0], out keys);
                    long.TryParse(info[1], out values);
                }
                list.Add(new SnapshotInfo { File = f, Name = name, Taken = taken, Roots = roots, Keys = keys, Values = values, Bytes = new FileInfo(f).Length });
            }
            catch { /* damaged snapshot: skip */ }
        }
        return list.OrderByDescending(s => s.Taken).ToList();
    }

    public static void Delete(SnapshotInfo s)
    {
        File.Delete(s.File);
        if (File.Exists(s.File + ".info")) File.Delete(s.File + ".info");
    }

    static BinaryReader Open(string file, out string name, out DateTime taken, out string[] roots)
    {
        var fs = File.OpenRead(file);
        var r = new BinaryReader(new GZipStream(fs, CompressionMode.Decompress), Encoding.UTF8);
        if (r.ReadString() != Magic) { r.Dispose(); throw new InvalidDataException("Not a FreeKeeper snapshot"); }
        name = r.ReadString();
        taken = new DateTime(r.ReadInt64());
        roots = new string[r.ReadInt32()];
        for (int i = 0; i < roots.Length; i++) roots[i] = r.ReadString();
        return r;
    }

    sealed record KeyRec(string Path, List<SnapValue> Values);

    static IEnumerable<KeyRec> Read(BinaryReader r)
    {
        while (r.ReadByte() == 1)
        {
            var path = r.ReadString();
            int n = r.ReadInt32();
            var vals = new List<SnapValue>(n);
            for (int i = 0; i < n; i++)
            {
                var name = r.ReadString();
                int type = r.ReadInt32();
                int len = r.ReadInt32();
                if (r.ReadByte() == 1)
                {
                    var data = r.ReadBytes(len);
                    vals.Add(new SnapValue(name, type, len, data, Fnv(data)));
                }
                else vals.Add(new SnapValue(name, type, len, null, r.ReadUInt64()));
            }
            yield return new KeyRec(path, vals);
        }
    }

    // ---------- comparing ----------

    /// <summary>What changed from snapshot A (before) to snapshot B (after). Only the roots both share are compared.</summary>
    public static List<RegChange> Compare(string fileA, string fileB, CancellationToken ct, int limit = 100_000)
    {
        using var ra = Open(fileA, out _, out _, out var rootsA);
        using var rb = Open(fileB, out _, out _, out var rootsB);
        bool InScope(string path, string[] roots) => roots.Any(x => path.Equals(x, StringComparison.OrdinalIgnoreCase) || path.StartsWith(x + "\\", StringComparison.OrdinalIgnoreCase));

        var changes = new List<RegChange>();
        using var ea = Read(ra).GetEnumerator();
        using var eb = Read(rb).GetEnumerator();
        bool hasA = ea.MoveNext(), hasB = eb.MoveNext();
        string? addedRoot = null, removedRoot = null;
        long n = 0;

        while ((hasA || hasB) && changes.Count < limit)
        {
            if ((++n & 4095) == 0) ct.ThrowIfCancellationRequested();
            int c = !hasA ? 1 : !hasB ? -1 : ComparePath(ea.Current.Path, eb.Current.Path);
            if (c < 0)
            {
                var k = ea.Current;
                if (InScope(k.Path, rootsB))
                {
                    bool nested = removedRoot != null && k.Path.StartsWith(removedRoot + "\\", StringComparison.OrdinalIgnoreCase);
                    if (!nested) removedRoot = k.Path;
                    changes.Add(new RegChange { Kind = ChangeKind.KeyRemoved, KeyPath = k.Path, KeyValues = k.Values, Nested = nested });
                }
                hasA = ea.MoveNext();
            }
            else if (c > 0)
            {
                var k = eb.Current;
                if (InScope(k.Path, rootsA))
                {
                    bool nested = addedRoot != null && k.Path.StartsWith(addedRoot + "\\", StringComparison.OrdinalIgnoreCase);
                    if (!nested) addedRoot = k.Path;
                    changes.Add(new RegChange { Kind = ChangeKind.KeyAdded, KeyPath = k.Path, KeyValues = k.Values, Nested = nested });
                }
                hasB = eb.MoveNext();
            }
            else
            {
                CompareValues(ea.Current, eb.Current, changes);
                hasA = ea.MoveNext();
                hasB = eb.MoveNext();
            }
        }
        return changes;
    }

    static void CompareValues(KeyRec a, KeyRec b, List<RegChange> changes)
    {
        int i = 0, j = 0;
        while (i < a.Values.Count || j < b.Values.Count)
        {
            int c = i >= a.Values.Count ? 1 : j >= b.Values.Count ? -1
                : string.Compare(a.Values[i].Name, b.Values[j].Name, StringComparison.OrdinalIgnoreCase);
            if (c < 0) { changes.Add(new RegChange { Kind = ChangeKind.ValueRemoved, KeyPath = a.Path, ValueName = a.Values[i].Name, Old = a.Values[i] }); i++; }
            else if (c > 0) { changes.Add(new RegChange { Kind = ChangeKind.ValueAdded, KeyPath = b.Path, ValueName = b.Values[j].Name, New = b.Values[j] }); j++; }
            else
            {
                var va = a.Values[i];
                var vb = b.Values[j];
                if (va.Type != vb.Type || va.Length != vb.Length || va.Hash != vb.Hash)
                    changes.Add(new RegChange { Kind = ChangeKind.ValueChanged, KeyPath = a.Path, ValueName = va.Name, Old = va, New = vb });
                i++;
                j++;
            }
        }
    }

    /// <summary>Segment-by-segment, case-insensitive — the same order the snapshot walk writes keys in.</summary>
    public static int ComparePath(string a, string b)
    {
        int i = 0, j = 0;
        while (true)
        {
            int ea = a.IndexOf('\\', i); if (ea < 0) ea = a.Length;
            int eb = b.IndexOf('\\', j); if (eb < 0) eb = b.Length;
            int c = a.AsSpan(i, ea - i).CompareTo(b.AsSpan(j, eb - j), StringComparison.OrdinalIgnoreCase);
            if (c != 0) return c;
            bool endA = ea >= a.Length, endB = eb >= b.Length;
            if (endA && endB) return 0;
            if (endA) return -1;
            if (endB) return 1;
            i = ea + 1;
            j = eb + 1;
        }
    }

    // ---------- noise ----------

    static readonly string[] Noise =
    [
        @"\Explorer\UserAssist", @"\Explorer\RecentDocs", @"\Explorer\ComDlg32", @"\Shell\BagMRU", @"\Shell\Bags", @"\Explorer\FeatureUsage",
        @"\Explorer\SessionInfo", @"\Explorer\StartPage2", @"\Explorer\TypedPaths", @"\Explorer\RunMRU", @"\CloudStore\", @"\Diagnostics\",
        @"\Tracing\", @"\WINEVT\", @"\Windows Defender", @"\Cryptography\RNG", @"\Prefetcher", @"\Services\bam\State", @"\Services\Tcpip\Parameters\Interfaces",
        @"\Services\Tcpip6\Parameters\Interfaces", @"\Windows Search", @"\Notifications\", @"\PushNotifications", @"\MuiCache", @"\DeliveryOptimization",
        @"\Compatibility Assistant", @"\Windows\CurrentVersion\Search", @"\TaskFlow", @"\SystemProtectedUserData", @"\WindowsUpdate\", @"\Shell\MuiCache",
        @"\Explorer\Streams", @"\CapabilityAccessManager\ConsentStore", @"\Control\DeviceContainers", @"\SMI\Store", @"\Perflib\", @"\Group Policy\State",
        @"\Explorer\ShellFolders", @"\Internet Settings\Connections", @"\Internet Settings\5.0\Cache", @"\Windows NT\CurrentVersion\AppCompatFlags",
        @"\Services\SharedAccess\Epoch", @"\Control\Session Manager\Memory Management\PrefetchParameters", @"\SystemCertificates\", @"\SettingSync",
    ];

    public static bool IsNoise(RegChange c) => Noise.Any(n => c.KeyPath.Contains(n, StringComparison.OrdinalIgnoreCase));

    // ---------- exporting ----------

    /// <summary>A .reg file that puts the "before" state back: removes added keys/values, restores removed and changed ones.</summary>
    public static (string Text, int Skipped) UndoReg(IEnumerable<RegChange> changes) => BuildReg(changes, undo: true);

    /// <summary>A .reg file that applies the same changes elsewhere (e.g. copy an app's settings to another PC).</summary>
    public static (string Text, int Skipped) ApplyReg(IEnumerable<RegChange> changes) => BuildReg(changes, undo: false);

    static (string, int) BuildReg(IEnumerable<RegChange> changes, bool undo)
    {
        var reg = new RegFile();
        reg.Comment(undo ? "FreeKeeper: undo these registry changes (puts back how things were in the first snapshot)."
                         : "FreeKeeper: apply these registry changes.");
        int skipped = 0;
        IEnumerable<(string, int, byte[]?)> Vals(IEnumerable<SnapValue> vs)
        {
            foreach (var v in vs)
            {
                if (v.Data == null) { skipped++; continue; }
                yield return (v.Name, v.Type, v.Data);
            }
        }

        foreach (var c in changes)
        {
            bool add = undo ? c.Kind is ChangeKind.KeyRemoved : c.Kind is ChangeKind.KeyAdded;
            bool del = undo ? c.Kind is ChangeKind.KeyAdded : c.Kind is ChangeKind.KeyRemoved;
            if (add) reg.AddRaw(c.KeyPath, Vals(c.KeyValues ?? []).ToList());
            else if (del) { if (!c.Nested) reg.AddRaw(c.KeyPath, [], deleteKey: true); }
            else
            {
                var target = c.Kind switch
                {
                    ChangeKind.ValueAdded => undo ? null : c.New,
                    ChangeKind.ValueRemoved => undo ? c.Old : null,
                    _ => undo ? c.Old : c.New,
                };
                if (target == null) reg.AddRaw(c.KeyPath, [(c.ValueName!, 0, null)]); // "name"=- deletes it
                else if (target.Data == null) skipped++;
                else reg.AddRaw(c.KeyPath, [(target.Name, target.Type, target.Data)]);
            }
        }
        var tmp = Path.GetTempFileName();
        reg.Save(tmp);
        var text = File.ReadAllText(tmp);
        File.Delete(tmp);
        return (text, skipped);
    }

    /// <summary>Readable form of a stored value.</summary>
    public static string Describe(SnapValue? v)
    {
        if (v == null) return "";
        if (v.Data == null) return $"({v.Length:N0} bytes)";
        return RegValueText.Format(v.Type, v.Data);
    }

    public static ulong Fnv(byte[] data)
    {
        ulong h = 14695981039346656037;
        foreach (var b in data) { h ^= b; h *= 1099511628211; }
        return h;
    }
}

/// <summary>Turns raw registry data into text the way regedit shows it.</summary>
public static class RegValueText
{
    public static string TypeName(int type) => type switch
    {
        0 => "REG_NONE", 1 => "REG_SZ", 2 => "REG_EXPAND_SZ", 3 => "REG_BINARY", 4 => "REG_DWORD", 5 => "REG_DWORD_BIG_ENDIAN",
        6 => "REG_LINK", 7 => "REG_MULTI_SZ", 8 => "REG_RESOURCE_LIST", 9 => "REG_FULL_RESOURCE_DESCRIPTOR",
        10 => "REG_RESOURCE_REQUIREMENTS_LIST", 11 => "REG_QWORD", _ => $"0x{type:x}",
    };

    public static string Format(int type, byte[] data, int maxBinary = 64)
    {
        switch (type)
        {
            case 1 or 2 or 6:
                return Encoding.Unicode.GetString(data).TrimEnd('\0');
            case 7:
                return string.Join(" | ", Encoding.Unicode.GetString(data).TrimEnd('\0').Split('\0'));
            case 4 when data.Length >= 4:
                var d = BitConverter.ToUInt32(data);
                return $"0x{d:x8} ({d})";
            case 11 when data.Length >= 8:
                var q = BitConverter.ToUInt64(data);
                return $"0x{q:x16} ({q})";
            default:
                if (data.Length == 0) return "(zero-length binary value)";
                var hex = Convert.ToHexString(data, 0, Math.Min(data.Length, maxBinary)).ToLowerInvariant();
                var sb = new StringBuilder();
                for (int i = 0; i < hex.Length; i += 2) { if (i > 0) sb.Append(' '); sb.Append(hex, i, 2); }
                if (data.Length > maxBinary) sb.Append($" … ({data.Length:N0} bytes)");
                return sb.ToString();
        }
    }
}
