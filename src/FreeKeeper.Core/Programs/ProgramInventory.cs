using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using FreeKeeper.Core.History;
using FreeKeeper.Core.Util;
using Microsoft.Win32;

namespace FreeKeeper.Core.Programs;

public static class ProgramInventory
{
    const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    static readonly string[] SkipReleaseTypes = ["Update", "Hotfix", "Security Update", "Service Pack"];

    public static List<InstalledProgram> LoadWin32()
    {
        var list = new List<InstalledProgram>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        (RegistryHive, RegistryView)[] sources =
        [
            (RegistryHive.LocalMachine, RegistryView.Registry64),
            (RegistryHive.LocalMachine, RegistryView.Registry32),
            (RegistryHive.CurrentUser, RegistryView.Registry64),
        ];

        foreach (var (hive, view) in sources)
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var root = baseKey.OpenSubKey(UninstallKey);
            if (root == null) continue;
            foreach (var sub in root.GetSubKeyNames())
            {
                try
                {
                    using var k = root.OpenSubKey(sub);
                    if (k == null) continue;
                    var p = Read(k, sub, hive, view);
                    if (p != null && seen.Add(p.Name + "|" + p.Version)) list.Add(p);
                }
                catch { /* unreadable entry */ }
            }
        }
        return list;
    }

    static InstalledProgram? Read(RegistryKey k, string sub, RegistryHive hive, RegistryView view)
    {
        var name = (k.GetValue("DisplayName") as string)?.Trim();
        if (string.IsNullOrEmpty(name)) return null;
        if (k.GetValue("SystemComponent") is int sc && sc == 1) return null;
        if (k.GetValue("ParentKeyName") != null) return null;
        if (k.GetValue("ReleaseType") is string rt && SkipReleaseTypes.Contains(rt, StringComparer.OrdinalIgnoreCase)) return null;

        bool isMsi = k.GetValue("WindowsInstaller") is int wi && wi == 1 && Guid.TryParse(sub, out _);
        var uninstall = k.GetValue("UninstallString") as string;
        if (string.IsNullOrWhiteSpace(uninstall) && !isMsi) return null;

        DateTime? date = null;
        if (k.GetValue("InstallDate") is string ds &&
            DateTime.TryParseExact(ds.Trim(), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            date = d;
        date ??= LastWriteTime(k);

        long size = k.GetValue("EstimatedSize") is int kb && kb > 0 ? kb * 1024L : 0;

        return new InstalledProgram
        {
            Name = name,
            Publisher = (k.GetValue("Publisher") as string)?.Trim() ?? "",
            Version = (k.GetValue("DisplayVersion") as string)?.Trim() ?? "",
            InstallDate = date,
            SizeBytes = size,
            UninstallString = uninstall,
            QuietUninstallString = k.GetValue("QuietUninstallString") as string,
            ModifyPath = k.GetValue("ModifyPath") as string,
            InstallLocation = (k.GetValue("InstallLocation") as string)?.Trim().Trim('"'),
            DisplayIcon = (k.GetValue("DisplayIcon") as string)?.Trim(),
            NoModify = k.GetValue("NoModify") is int nm && nm == 1,
            IsMsi = isMsi,
            ProductCode = isMsi ? sub : null,
            Hive = hive,
            View = view,
            SubKey = $"{UninstallKey}\\{sub}",
        };
    }

    static DateTime? LastWriteTime(RegistryKey k)
    {
        try
        {
            return Native.RegQueryInfoKeyW(k.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                       IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out var ft) == 0
                ? DateTime.FromFileTime(ft).Date : null;
        }
        catch { return null; }
    }

    public static bool EntryExists(InstalledProgram p)
    {
        if (p.IsStore || p.SubKey == null) return false;
        using var baseKey = RegistryKey.OpenBaseKey(p.Hive, p.View);
        using var k = baseKey.OpenSubKey(p.SubKey);
        return k != null;
    }

    /// <summary>Launches the program's own uninstaller. Returns the process (may exit early for self-copying uninstallers).</summary>
    public static Process? StartUninstall(InstalledProgram p, bool quiet)
    {
        if (p.IsStore)
        {
            var script = $"Remove-AppxPackage -Package '{p.PackageFullName}'";
            var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
            return Process.Start(new ProcessStartInfo(Shell.SystemTool(@"WindowsPowerShell\v1.0\powershell.exe"),
                $"-NoProfile -NonInteractive -EncodedCommand {encoded}") { UseShellExecute = false, CreateNoWindow = true });
        }

        if (p.IsMsi && p.ProductCode != null && (quiet || p.UninstallString == null ||
                                                 p.UninstallString.Contains("msiexec", StringComparison.OrdinalIgnoreCase)))
            return Process.Start(new ProcessStartInfo(Shell.SystemTool("msiexec.exe"), $"/x {p.ProductCode}" + (quiet ? " /qb-!" : ""))
                { UseShellExecute = true });

        var cmd = quiet && p.QuietUninstallString != null ? p.QuietUninstallString : p.UninstallString;
        return StartCommand(cmd);
    }

    public static Process? StartModify(InstalledProgram p)
    {
        if (p.ModifyPath != null) return StartCommand(p.ModifyPath);
        if (p.IsMsi && p.ProductCode != null)
            return Process.Start(new ProcessStartInfo(Shell.SystemTool("msiexec.exe"), $"/i {p.ProductCode}") { UseShellExecute = true });
        return null;
    }

    static Process? StartCommand(string? command)
    {
        var (file, args) = CommandLine.Split(command);
        if (file.Length == 0) throw new InvalidOperationException("This program has no uninstall command.");
        var psi = new ProcessStartInfo(file, args) { UseShellExecute = true };
        var dir = Path.GetDirectoryName(file);
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) psi.WorkingDirectory = dir;
        return Process.Start(psi);
    }

    /// <summary>Deletes an uninstall entry that no longer has a program behind it. Backs it up first.</summary>
    public static void RemoveEntry(InstalledProgram p)
    {
        if (p.SubKey == null) return;
        var backup = RegBackup.ExportKey(p.RegPath, $"Uninstall entry {p.Name}")
                     ?? throw new InvalidOperationException("Couldn't back up the registry entry, so nothing was removed.");
        using var baseKey = RegistryKey.OpenBaseKey(p.Hive, p.View);
        baseKey.DeleteSubKeyTree(p.SubKey, throwOnMissingSubKey: false);
        ActionLog.Add("Programs", $"Removed uninstall entry for {p.Name}", backup);
    }

    // ---------- Store apps ----------

    sealed record AppxRow(string N, string F, string P, string V, string L);

    public static List<InstalledProgram> LoadStore()
    {
        const string script =
            "$r=@(Get-AppxPackage -PackageTypeFilter Main | Where-Object { -not $_.IsFramework -and -not $_.NonRemovable -and $_.SignatureKind -ne 'System' } | " +
            "ForEach-Object { [pscustomobject]@{ N=$_.Name; F=$_.PackageFullName; P=$_.Publisher; V=$_.Version.ToString(); L=$_.InstallLocation } });" +
            "ConvertTo-Json -InputObject $r -Compress";
        var list = new List<InstalledProgram>();
        try
        {
            var res = Shell.PowerShell(script);
            var json = res.Output.Trim();
            int start = json.IndexOf('[');
            if (start < 0) return list;
            var rows = JsonSerializer.Deserialize<List<AppxRow>>(json[start..]) ?? [];
            foreach (var row in rows)
            {
                var (display, publisher, logo) = ReadManifest(row);
                DateTime? date = null;
                try { if (Directory.Exists(row.L)) date = Directory.GetCreationTime(row.L).Date; } catch { }
                list.Add(new InstalledProgram
                {
                    Name = display ?? row.N, Publisher = publisher ?? "", Version = row.V, InstallDate = date,
                    InstallLocation = row.L, IsStore = true, PackageFullName = row.F, DisplayIcon = logo,
                });
            }
        }
        catch { /* PowerShell unavailable — just show Win32 programs */ }
        return list;
    }

    static (string? Name, string? Publisher, string? Logo) ReadManifest(AppxRow row)
    {
        try
        {
            var manifest = Path.Combine(row.L, "AppxManifest.xml");
            if (!File.Exists(manifest)) return default;
            var doc = XDocument.Load(manifest);
            var props = doc.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "Properties");
            string? Get(string n) => props?.Elements().FirstOrDefault(e => e.Name.LocalName == n)?.Value;
            return (Resolve(row, Get("DisplayName")), Resolve(row, Get("PublisherDisplayName")), null);
        }
        catch { return default; }
    }

    static unsafe string? Resolve(AppxRow row, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (!value.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) return value;
        var res = value[12..];
        var candidates = res.StartsWith("//") ? new[] { "ms-resource:" + res }
            : res.StartsWith('/') ? new[] { $"ms-resource://{row.N}{res}" }
            : new[] { $"ms-resource://{row.N}/Resources/{res}", $"ms-resource://{row.N}/{res}" };
        var buf = stackalloc char[512];
        foreach (var c in candidates)
        {
            if (Native.SHLoadIndirectString($"@{{{row.F}? {c}}}", buf, 512, IntPtr.Zero) == 0)
            {
                var s = new string(buf);
                if (s.Length > 0 && !s.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) return s;
            }
        }
        return null;
    }
}
