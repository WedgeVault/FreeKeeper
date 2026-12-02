using System.Runtime.InteropServices;
using System.Text;

namespace FreeKeeper.Core.Cleaning;

/// <summary>
/// Cookie cleaning with a keep-list, so you stay signed in to the sites you choose.
/// Uses the SQLite engine built into Windows (winsqlite3.dll) — no extra libraries.
/// With an empty keep-list the cookie databases are simply deleted, like before.
/// </summary>
public static class CookieCleaner
{
    /// <summary>Domains to keep, e.g. "google.com" (also keeps its sub-domains).</summary>
    public static IReadOnlyList<string> KeepList { get; set; } = [];

    public sealed record Store(string Table, string HostColumn);

    public static readonly Store Chromium = new("cookies", "host_key");
    public static readonly Store Firefox = new("moz_cookies", "host");

    /// <summary>Normalizes "https://www.Google.com/x" or ".google.com" to "google.com"; null when it isn't a domain.</summary>
    public static string? NormalizeDomain(string text)
    {
        var s = text.Trim().ToLowerInvariant();
        int scheme = s.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0) s = s[(scheme + 3)..];
        int slash = s.IndexOfAny(['/', ':', '?', '#']);
        if (slash >= 0) s = s[..slash];
        s = s.Trim('.');
        if (s.StartsWith("www.")) s = s[4..];
        if (s.Length < 3 || !s.Contains('.') || s.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '.' or '-'))) return null;
        return s;
    }

    public static bool Keeps(string host, IReadOnlyList<string> keep)
    {
        var h = host.Trim().TrimStart('.').ToLowerInvariant();
        foreach (var k in keep)
            if (h == k || h.EndsWith("." + k, StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>Measures (delete=false) or cleans one browser's cookie databases.</summary>
    public static CleanMeasure Run(IEnumerable<string> dbGlobs, Store store, bool delete)
    {
        var keep = KeepList.Select(NormalizeDomain).OfType<string>().Distinct().ToList();
        long bytes = 0;
        int count = 0;
        foreach (var db in Files(dbGlobs))
        {
            long size = new FileInfo(db).Length;
            if (keep.Count == 0)
            {
                // No keep-list: the whole database goes (the browser makes a fresh one).
                if (!delete) { bytes += size; count += Math.Max(1, SafeCount(db, store, keep)); continue; }
                int n = SafeCount(db, store, keep);
                bool gone = true;
                foreach (var f in new[] { db, db + "-journal", db + "-wal", db + "-shm" })
                {
                    try { if (File.Exists(f)) File.Delete(f); }
                    catch { if (f == db) gone = false; }
                }
                if (gone) { bytes += size; count += Math.Max(1, n); }
                continue;
            }

            using var conn = Sqlite.Open(db, readOnly: !delete);
            if (conn == null) continue;
            int total = conn.Scalar($"SELECT COUNT(*) FROM {store.Table}");
            var where = Where(store, keep);
            int doomed = conn.Scalar($"SELECT COUNT(*) FROM {store.Table} WHERE {where}");
            if (doomed <= 0) continue;
            if (delete)
            {
                if (!conn.Exec($"DELETE FROM {store.Table} WHERE {where}")) continue;
                doomed = conn.Changes;
            }
            count += doomed;
            bytes += total > 0 ? size * doomed / total : 0;
        }
        return new CleanMeasure(bytes, count);
    }

    /// <summary>Every cookie domain in the given databases with its cookie count (for the keep-list picker).</summary>
    public static Dictionary<string, int> Domains(IEnumerable<string> dbGlobs, Store store)
    {
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var db in Files(dbGlobs))
        {
            using var conn = Sqlite.Open(db, readOnly: true);
            if (conn == null) continue;
            foreach (var host in conn.Strings($"SELECT {store.HostColumn} FROM {store.Table}"))
            {
                var d = BaseDomain(host);
                if (d != null) result[d] = result.GetValueOrDefault(d) + 1;
            }
        }
        return result;
    }

    /// <summary>"accounts.google.com" → "google.com", "bbc.co.uk" stays (simple two-level public-suffix rule).</summary>
    public static string? BaseDomain(string host)
    {
        var h = NormalizeDomain(host);
        if (h == null) return null;
        var parts = h.Split('.');
        if (parts.Length <= 2) return h;
        bool shortSld = parts[^2].Length <= 3 && parts[^1].Length == 2 && parts[^2] is "co" or "com" or "net" or "org" or "gov" or "ac" or "edu";
        return string.Join('.', parts[^(shortSld ? 3 : 2)..]);
    }

    static string Where(Store store, List<string> keep)
    {
        var sb = new StringBuilder("NOT (0");
        foreach (var k in keep) // NormalizeDomain only lets [a-z0-9.-] through, so this is safe to inline
            sb.Append($" OR {store.HostColumn} = '{k}' OR {store.HostColumn} = '.{k}' OR {store.HostColumn} LIKE '%.{k}'");
        return sb.Append(')').ToString();
    }

    static int SafeCount(string db, Store store, List<string> keep)
    {
        using var conn = Sqlite.Open(db, readOnly: true);
        return conn?.Scalar($"SELECT COUNT(*) FROM {store.Table}") ?? 0;
    }

    static IEnumerable<string> Files(IEnumerable<string> globs)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in globs)
            foreach (var f in PathExpander.Expand(g))
                if (File.Exists(f) && seen.Add(f)) yield return f;
    }
}

/// <summary>A tiny wrapper over Windows' own SQLite (System32\winsqlite3.dll).</summary>
public sealed class Sqlite : IDisposable
{
    const string Dll = "winsqlite3.dll";
    const int SQLITE_OK = 0, SQLITE_ROW = 100, OPEN_READONLY = 1, OPEN_READWRITE = 2, OPEN_CREATE = 4;

    [DllImport(Dll)] static extern int sqlite3_open_v2(byte[] filename, out IntPtr db, int flags, IntPtr vfs);
    [DllImport(Dll)] static extern int sqlite3_close_v2(IntPtr db);
    [DllImport(Dll)] static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr cb, IntPtr arg, out IntPtr err);
    [DllImport(Dll)] static extern void sqlite3_free(IntPtr p);
    [DllImport(Dll)] static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int nByte, out IntPtr stmt, IntPtr tail);
    [DllImport(Dll)] static extern int sqlite3_step(IntPtr stmt);
    [DllImport(Dll)] static extern int sqlite3_finalize(IntPtr stmt);
    [DllImport(Dll)] static extern long sqlite3_column_int64(IntPtr stmt, int col);
    [DllImport(Dll)] static extern IntPtr sqlite3_column_text(IntPtr stmt, int col);
    [DllImport(Dll)] static extern int sqlite3_changes(IntPtr db);
    [DllImport(Dll)] static extern int sqlite3_busy_timeout(IntPtr db, int ms);

    IntPtr _db;
    Sqlite(IntPtr db) => _db = db;

    static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s + "\0");

    /// <summary>Opens a database, or returns null if it's locked/damaged/not SQLite.</summary>
    public static Sqlite? Open(string file, bool readOnly, bool create = false)
    {
        try
        {
            int flags = readOnly ? OPEN_READONLY : OPEN_READWRITE | (create ? OPEN_CREATE : 0);
            if (sqlite3_open_v2(Utf8(file), out var db, flags, IntPtr.Zero) != SQLITE_OK)
            {
                if (db != IntPtr.Zero) sqlite3_close_v2(db);
                return null;
            }
            sqlite3_busy_timeout(db, 1500);
            var conn = new Sqlite(db);
            if (conn.Scalar("SELECT COUNT(*) FROM sqlite_master") < 0) { conn.Dispose(); return null; }
            return conn;
        }
        catch (DllNotFoundException) { return null; }
        catch (EntryPointNotFoundException) { return null; }
    }

    public bool Exec(string sql)
    {
        int rc = sqlite3_exec(_db, Utf8(sql), IntPtr.Zero, IntPtr.Zero, out var err);
        if (err != IntPtr.Zero) sqlite3_free(err);
        return rc == SQLITE_OK;
    }

    public int Changes => sqlite3_changes(_db);

    /// <summary>First column of the first row as a number; -1 on error.</summary>
    public int Scalar(string sql)
    {
        if (sqlite3_prepare_v2(_db, Utf8(sql), -1, out var stmt, IntPtr.Zero) != SQLITE_OK) return -1;
        try { return sqlite3_step(stmt) == SQLITE_ROW ? (int)sqlite3_column_int64(stmt, 0) : -1; }
        finally { sqlite3_finalize(stmt); }
    }

    public List<string> Strings(string sql)
    {
        var list = new List<string>();
        if (sqlite3_prepare_v2(_db, Utf8(sql), -1, out var stmt, IntPtr.Zero) != SQLITE_OK) return list;
        try
        {
            while (sqlite3_step(stmt) == SQLITE_ROW)
            {
                var p = sqlite3_column_text(stmt, 0);
                if (p != IntPtr.Zero) list.Add(Marshal.PtrToStringUTF8(p) ?? "");
            }
        }
        finally { sqlite3_finalize(stmt); }
        return list;
    }

    public void Dispose()
    {
        if (_db != IntPtr.Zero) { sqlite3_close_v2(_db); _db = IntPtr.Zero; }
    }
}
