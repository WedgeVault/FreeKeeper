namespace FreeKeeper.Core.Util;

/// <summary>Guards against ever deleting a folder that matters to Windows or the user profile.</summary>
public static class SafePaths
{
    static readonly Lazy<string[]> ProtectedDirs = new(() =>
    {
        string Sf(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        var local = Sf(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Sf(Environment.SpecialFolder.ApplicationData);
        var profile = Sf(Environment.SpecialFolder.UserProfile);
        var list = new[]
        {
            Sf(Environment.SpecialFolder.Windows), Environment.SystemDirectory,
            Sf(Environment.SpecialFolder.ProgramFiles), Sf(Environment.SpecialFolder.ProgramFilesX86),
            Sf(Environment.SpecialFolder.CommonProgramFiles), Sf(Environment.SpecialFolder.CommonProgramFilesX86),
            Sf(Environment.SpecialFolder.CommonApplicationData), profile, Path.GetDirectoryName(profile) ?? "",
            roaming, local, Path.Combine(profile, "AppData"), Path.Combine(profile, "AppData", "LocalLow"),
            Path.Combine(local, "Programs"), Path.Combine(local, "Packages"), Path.Combine(local, "Temp"),
            Path.Combine(local, "Microsoft"), Path.Combine(roaming, "Microsoft"),
            Path.Combine(Sf(Environment.SpecialFolder.CommonApplicationData), "Microsoft"),
            Sf(Environment.SpecialFolder.StartMenu), Sf(Environment.SpecialFolder.Programs),
            Sf(Environment.SpecialFolder.CommonStartMenu), Sf(Environment.SpecialFolder.CommonPrograms),
            Sf(Environment.SpecialFolder.Desktop), Sf(Environment.SpecialFolder.MyDocuments),
            Sf(Environment.SpecialFolder.MyPictures), Sf(Environment.SpecialFolder.MyMusic), Sf(Environment.SpecialFolder.MyVideos),
            Path.Combine(profile, "Downloads"), Sf(Environment.SpecialFolder.Startup), Sf(Environment.SpecialFolder.CommonStartup),
        };
        return list.Where(p => p.Length > 0).Select(Normalize).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    });

    public static string Normalize(string path)
    {
        try { return Path.GetFullPath(path).TrimEnd('\\'); }
        catch { return path.TrimEnd('\\'); }
    }

    /// <summary>True for drive roots, system/profile folders, and any ancestor of those.</summary>
    public static bool IsProtected(string path)
    {
        var p = Normalize(path);
        if (p.Length <= 3) return true; // "C:" or "C:\"
        foreach (var prot in ProtectedDirs.Value)
        {
            if (prot.Equals(p, StringComparison.OrdinalIgnoreCase)) return true;
            if (prot.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    public static bool IsUnder(string path, string root)
    {
        var p = Normalize(path);
        var r = Normalize(root);
        return p.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase);
    }
}
