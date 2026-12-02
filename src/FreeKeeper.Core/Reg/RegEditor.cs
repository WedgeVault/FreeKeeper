using System.Runtime.InteropServices;
using System.Text;
using FreeKeeper.Core.History;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace FreeKeeper.Core.Reg;

public sealed record RegValueInfo(string Name, int Type, byte[] Data)
{
    public string DisplayName => Name.Length == 0 ? "(Default)" : Name;
    public bool NotSet => Type == -1;
    public string TypeName => RegValueText.TypeName(NotSet ? 1 : Type);
    public string DataText => NotSet ? "(value not set)" : RegValueText.Format(Type, Data);
}

public sealed record SearchHit(string KeyPath, string? ValueName, string What, string Data);

/// <summary>Registry editing for the built-in editor. Every delete and overwrite is backed up to a .reg file first.</summary>
public static class RegEditor
{
    public static List<string> SubKeys(string path)
    {
        using var key = RegPath.Open(path);
        return key == null ? [] : RegFile.SafeSubKeyNames(key).ToList();
    }

    public static bool HasSubKeys(string path)
    {
        try { using var key = RegPath.Open(path); return key != null && key.SubKeyCount > 0; }
        catch { return false; }
    }

    public static List<RegValueInfo>? Values(string path)
    {
        using var key = RegPath.Open(path);
        if (key == null) return null;
        var list = new List<RegValueInfo>();
        foreach (var name in RegFile.SafeValueNames(key))
            if (RegRaw.Read(key, name) is { } raw) list.Add(new RegValueInfo(name, raw.Type, raw.Data));
        if (!list.Any(v => v.Name.Length == 0)) list.Insert(0, new RegValueInfo("", -1, [])); // regedit always shows (Default), "value not set"
        return list.OrderBy(v => v.Name.Length == 0 ? 0 : 1).ThenBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static bool Exists(string path)
    {
        try { using var k = RegPath.Open(path); return k != null; } catch { return false; }
    }

    public static void SetValue(string path, string name, int type, byte[] data, bool existed)
    {
        string? backup = null;
        if (existed)
        {
            var reg = new RegFile();
            reg.AddValue(path, name);
            backup = reg.SaveBackup($"value {name}");
        }
        using var key = RegPath.Open(path, writable: true) ?? throw new UnauthorizedAccessException("FreeKeeper can't write to this key.");
        Check(RegSetValueExW(key.Handle, name.Length == 0 ? null : name, 0, type, data, data.Length));
        ActionLog.Add("Registry", $"{(existed ? "Changed" : "Created")} value \"{(name.Length == 0 ? "(Default)" : name)}\" in {path}", backup);
    }

    public static void CreateKey(string parent, string name)
    {
        using var key = RegPath.Open(parent, writable: true) ?? throw new UnauthorizedAccessException("FreeKeeper can't write to this key.");
        using var _ = key.CreateSubKey(name);
        ActionLog.Add("Registry", $"Created key {parent}\\{name}");
    }

    public static string DeleteKey(string path)
    {
        if (RegPath.IsProtectedKey(path)) throw new InvalidOperationException("FreeKeeper won't delete this key: Windows depends on it.");
        var reg = new RegFile();
        reg.AddKeyTree(path);
        var backup = reg.SaveBackup($"key {RegPath.Leaf(path)}");
        using var parent = RegPath.Open(RegPath.Parent(path), writable: true) ?? throw new UnauthorizedAccessException("FreeKeeper can't change the parent key.");
        parent.DeleteSubKeyTree(RegPath.Leaf(path), throwOnMissingSubKey: false);
        ActionLog.Add("Registry", $"Deleted key {path}", backup);
        return backup;
    }

    public static void DeleteValues(string path, IReadOnlyList<string> names)
    {
        var reg = new RegFile();
        foreach (var n in names) reg.AddValue(path, n);
        var backup = reg.SaveBackup($"values in {RegPath.Leaf(path)}");
        using var key = RegPath.Open(path, writable: true) ?? throw new UnauthorizedAccessException("FreeKeeper can't write to this key.");
        foreach (var n in names) key.DeleteValue(n, throwOnMissingValue: false);
        ActionLog.Add("Registry", names.Count == 1
            ? $"Deleted value \"{(names[0].Length == 0 ? "(Default)" : names[0])}\" from {path}"
            : $"Deleted {names.Count} values from {path}", backup);
    }

    public static void RenameValue(string path, string oldName, string newName)
    {
        using var key = RegPath.Open(path, writable: true) ?? throw new UnauthorizedAccessException("FreeKeeper can't write to this key.");
        if (RegRaw.Read(key, newName) != null) throw new InvalidOperationException($"There's already a value called \"{newName}\".");
        var raw = RegRaw.Read(key, oldName) ?? throw new InvalidOperationException("That value no longer exists.");
        Check(RegSetValueExW(key.Handle, newName, 0, raw.Type, raw.Data, raw.Data.Length));
        key.DeleteValue(oldName, false);
        ActionLog.Add("Registry", $"Renamed value \"{oldName}\" to \"{newName}\" in {path}");
    }

    public static void RenameKey(string path, string newName)
    {
        if (RegPath.IsProtectedKey(path)) throw new InvalidOperationException("FreeKeeper won't rename this key: Windows depends on it.");
        using var parent = RegPath.Open(RegPath.Parent(path), writable: true) ?? throw new UnauthorizedAccessException("FreeKeeper can't change the parent key.");
        using (var existing = parent.OpenSubKey(newName))
            if (existing != null) throw new InvalidOperationException($"There's already a key called \"{newName}\".");
        Check(RegRenameKey(parent.Handle, RegPath.Leaf(path), newName));
        ActionLog.Add("Registry", $"Renamed key {path} to {newName}");
    }

    public static void Export(string path, string file)
    {
        var reg = new RegFile();
        reg.AddKeyTree(path);
        reg.Save(file);
    }

    /// <summary>Searches key names, value names and text data under a key. Calls back with each hit.</summary>
    public static void Search(string start, string text, bool keys, bool values, bool data, bool wholeWord,
        Action<SearchHit> hit, Action<string> progress, CancellationToken ct, int max = 5000)
    {
        int found = 0;
        long visited = 0;
        bool Match(string s) => wholeWord ? s.Equals(text, StringComparison.OrdinalIgnoreCase) : s.Contains(text, StringComparison.OrdinalIgnoreCase);

        void Walk(RegistryKey key, string path, int depth)
        {
            if (found >= max || depth > 200) return;
            if ((++visited & 511) == 0) { ct.ThrowIfCancellationRequested(); progress(path); }
            if (keys && depth > 0 && Match(RegPath.Leaf(path))) { hit(new SearchHit(path, null, "Key", "")); found++; }
            if (values || data)
            {
                foreach (var name in RegFile.SafeValueNames(key))
                {
                    if (values && name.Length > 0 && Match(name))
                    {
                        hit(new SearchHit(path, name, "Value name", Preview(key, name))); found++;
                        continue;
                    }
                    if (!data) continue;
                    if (RegRaw.Read(key, name) is { } raw && raw.Type is 1 or 2 or 7)
                    {
                        var s = Encoding.Unicode.GetString(raw.Data).TrimEnd('\0').Replace('\0', ' ');
                        if (Match(s)) { hit(new SearchHit(path, name, "Data", s.Length > 200 ? s[..200] + "…" : s)); found++; }
                    }
                }
            }
            foreach (var sub in RegFile.SafeSubKeyNames(key))
            {
                if (found >= max) return;
                RegistryKey? child;
                try { child = key.OpenSubKey(sub); } catch { continue; }
                if (child == null) continue;
                using (child) Walk(child, path + "\\" + sub, depth + 1);
            }
        }

        var roots = start.Length == 0 || start.Equals("Computer", StringComparison.OrdinalIgnoreCase)
            ? RegPath.Hives.Where(h => h.Hive != RegistryHive.ClassesRoot && h.Hive != RegistryHive.CurrentConfig).Select(h => h.Name).ToArray()
            : new[] { start };
        foreach (var r in roots)
        {
            using var key = RegPath.Open(r);
            if (key != null) Walk(key, r, 0);
        }
    }

    static string Preview(RegistryKey key, string name) =>
        RegRaw.Read(key, name) is { } raw ? RegValueText.Format(raw.Type, raw.Data, 24) : "";

    static void Check(int rc)
    {
        if (rc == 5) throw new UnauthorizedAccessException("Windows won't let FreeKeeper change this (access denied).");
        if (rc != 0) throw new System.ComponentModel.Win32Exception(rc);
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    static extern int RegSetValueExW(SafeRegistryHandle key, string? name, int reserved, int type, byte[] data, int size);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    static extern int RegRenameKey(SafeRegistryHandle key, string subKey, string newName);
}
