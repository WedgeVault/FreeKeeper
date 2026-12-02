using System.Text;
using FreeKeeper.Core.History;
using Microsoft.Win32;

namespace FreeKeeper.Core.Reg;

/// <summary>
/// Writes regedit-compatible .reg files (Windows Registry Editor Version 5.00) straight from the registry API —
/// much faster than one reg.exe per key, and lets one backup file hold many keys and single values.
/// </summary>
public sealed class RegFile
{
    readonly StringBuilder _sb = new("Windows Registry Editor Version 5.00\r\n\r\n");
    public int Count { get; private set; }

    /// <summary>Adds a key and everything beneath it (as it is now).</summary>
    public void AddKeyTree(string fullPath)
    {
        using var key = RegPath.Open(fullPath);
        if (key == null) return;
        WriteTree(key, fullPath, 0);
    }

    void WriteTree(RegistryKey key, string path, int depth)
    {
        if (depth > 64) return;
        Header(path);
        foreach (var name in SafeValueNames(key)) Value(key, name);
        _sb.Append("\r\n");
        Count++;
        foreach (var sub in SafeSubKeyNames(key))
        {
            try
            {
                using var child = key.OpenSubKey(sub);
                if (child != null) WriteTree(child, path + "\\" + sub, depth + 1);
            }
            catch { /* unreadable subkey: skip */ }
        }
    }

    /// <summary>Adds a single value (as it is now) under its key header.</summary>
    public void AddValue(string keyPath, string valueName)
    {
        using var key = RegPath.Open(keyPath);
        if (key == null) return;
        Header(keyPath);
        Value(key, valueName);
        _sb.Append("\r\n");
        Count++;
    }

    /// <summary>Adds a key header and raw values (used by snapshot diffs).</summary>
    public void AddRaw(string keyPath, IEnumerable<(string Name, int Type, byte[]? Data)> values, bool deleteKey = false)
    {
        if (deleteKey) { _sb.Append("[-").Append(keyPath).Append("]\r\n\r\n"); Count++; return; }
        Header(keyPath);
        foreach (var (name, type, data) in values)
        {
            Name(name);
            if (data == null) _sb.Append('-');
            else Data(type, data);
            _sb.Append("\r\n");
        }
        _sb.Append("\r\n");
        Count++;
    }

    public void Comment(string text) => _sb.Append("; ").Append(text.Replace("\r", " ").Replace("\n", " ")).Append("\r\n");

    public void Save(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, _sb.ToString(), new UnicodeEncoding(false, true)); // UTF-16 LE with BOM, like regedit
    }

    /// <summary>Saves into FreeKeeper's backup folder and returns the file path.</summary>
    public string SaveBackup(string label)
    {
        var file = Path.Combine(ActionLog.BackupDir, $"{DateTime.Now:yyyyMMdd-HHmmss-fff} {RegBackup.Sanitize(label)}.reg");
        Save(file);
        return file;
    }

    void Header(string path) => _sb.Append('[').Append(path).Append("]\r\n");

    void Name(string name)
    {
        if (name.Length == 0) _sb.Append("@=");
        else _sb.Append('"').Append(Escape(name)).Append("\"=");
    }

    void Value(RegistryKey key, string name)
    {
        if (RegRaw.Read(key, name) is not { } v) return;
        Name(name);
        Data(v.Type, v.Data);
        _sb.Append("\r\n");
    }

    void Data(int type, byte[] data)
    {
        var kind = (RegistryValueKind)type;
        switch (kind)
        {
            case RegistryValueKind.String when FromUtf16(data) is var s && !s.Any(char.IsControl):
                _sb.Append('"').Append(Escape(s)).Append('"');
                break;
            case RegistryValueKind.DWord when data.Length == 4:
                _sb.Append("dword:").Append(BitConverter.ToUInt32(data).ToString("x8"));
                break;
            default:
                var tag = kind switch
                {
                    RegistryValueKind.Binary => "hex:",
                    RegistryValueKind.String => "hex(1):",
                    RegistryValueKind.ExpandString => "hex(2):",
                    RegistryValueKind.MultiString => "hex(7):",
                    RegistryValueKind.QWord => "hex(b):",
                    RegistryValueKind.DWord => "hex(4):",
                    RegistryValueKind.None => "hex(0):",
                    _ => $"hex({type:x}):",
                };
                _sb.Append(tag);
                int lineLen = tag.Length + 4;
                for (int i = 0; i < data.Length; i++)
                {
                    _sb.Append(data[i].ToString("x2"));
                    if (i < data.Length - 1)
                    {
                        _sb.Append(',');
                        lineLen += 3;
                        if (lineLen > 76) { _sb.Append("\\\r\n  "); lineLen = 2; }
                    }
                }
                break;
        }
    }

    public static byte[] ToBytes(RegistryValueKind kind, object? raw) => raw switch
    {
        null => [],
        byte[] b => b,
        int i => BitConverter.GetBytes(i),
        long l => BitConverter.GetBytes(l),
        string s => Encoding.Unicode.GetBytes(s + "\0"),
        string[] m => Encoding.Unicode.GetBytes(string.Concat(m.Select(x => x + "\0")) + "\0"),
        _ => Encoding.Unicode.GetBytes(raw.ToString() + "\0"),
    };

    static string FromUtf16(byte[] data) => Encoding.Unicode.GetString(data).TrimEnd('\0');

    static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

    internal static string[] SafeValueNames(RegistryKey key)
    {
        try { var n = key.GetValueNames(); Array.Sort(n, StringComparer.OrdinalIgnoreCase); return n; }
        catch { return []; }
    }

    internal static string[] SafeSubKeyNames(RegistryKey key)
    {
        try { var n = key.GetSubKeyNames(); Array.Sort(n, StringComparer.OrdinalIgnoreCase); return n; }
        catch { return []; }
    }
}

/// <summary>Reads a value exactly as stored (real type number + raw bytes), including types .NET doesn't know.</summary>
public static class RegRaw
{
    public readonly record struct Raw(int Type, byte[] Data);

    public static Raw? Read(RegistryKey key, string name)
    {
        try
        {
            int size = 0;
            int rc = Util.NativeAccess.QueryValue(key, name, out int type, null, ref size);
            if (rc != 0 && rc != 234) return null; // 234 = ERROR_MORE_DATA
            for (int attempt = 0; attempt < 4; attempt++)
            {
                var buf = new byte[size];
                rc = Util.NativeAccess.QueryValue(key, name, out type, buf, ref size);
                if (rc == 0) return new Raw(type, size == buf.Length ? buf : buf[..size]);
                if (rc != 234) return null;
            }
        }
        catch { }
        return null;
    }
}
