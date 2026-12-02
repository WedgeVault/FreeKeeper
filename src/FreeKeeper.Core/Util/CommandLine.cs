namespace FreeKeeper.Core.Util;

public static class CommandLine
{
    /// <summary>Splits a raw command line (as stored in Run keys / uninstall strings) into file + arguments.</summary>
    public static (string File, string Args) Split(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return ("", "");
        var cmd = Environment.ExpandEnvironmentVariables(command.Trim());

        if (cmd.StartsWith('"'))
        {
            int end = cmd.IndexOf('"', 1);
            if (end > 0) return (cmd[1..end], cmd[(end + 1)..].Trim());
            return (cmd.Trim('"'), "");
        }

        // Unquoted: take everything up to the first ".exe" (paths with spaces are common here).
        int exe = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exe > 0 && (exe + 4 == cmd.Length || cmd[exe + 4] == ' '))
            return (cmd[..(exe + 4)], cmd[(exe + 4)..].Trim());

        int space = cmd.IndexOf(' ');
        return space < 0 ? (cmd, "") : (cmd[..space], cmd[(space + 1)..].Trim());
    }

    /// <summary>Best-effort full path of the executable a command line launches, or null.</summary>
    public static string? ResolveExecutable(string? command)
    {
        var (file, _) = Split(command);
        if (file.Length == 0) return null;
        try
        {
            if (Path.IsPathRooted(file)) return File.Exists(file) ? file : null;
            foreach (var dir in new[] { Environment.SystemDirectory, Environment.GetFolderPath(Environment.SpecialFolder.Windows) }
                         .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)))
            {
                var candidate = Path.Combine(dir.Trim(), file);
                if (File.Exists(candidate)) return candidate;
                if (!candidate.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(candidate + ".exe")) return candidate + ".exe";
            }
        }
        catch { /* malformed path */ }
        return null;
    }
}
