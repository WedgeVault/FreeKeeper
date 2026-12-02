using System.Diagnostics;
using System.Text;

namespace FreeKeeper.Core.Updates;

public sealed record WingetPackage(string Name, string Id, string Version, string Available, string Source)
{
    /// <summary>winget can only list it under "require explicit targeting" (it won't update it in an "update all").</summary>
    public bool ExplicitOnly { get; init; }
    /// <summary>The Id column was cut short, so winget can't be pointed at it.</summary>
    public bool Truncated => Id.EndsWith('…');
}

public sealed record WingetResult(int ExitCode, string Message)
{
    public bool Ok => ExitCode == 0;
}

/// <summary>
/// The Software Updater: talks to the Windows Package Manager (winget) that ships with Windows 10/11.
/// FreeKeeper never contacts the internet itself here — winget does, and only when you press a button.
/// </summary>
public static class Winget
{
    /// <summary>Full path to winget.exe (the App Installer alias), or null when it isn't installed.</summary>
    public static string? Exe
    {
        get
        {
            var alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\winget.exe");
            if (File.Exists(alias)) return alias;
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                try { var p = Path.Combine(dir.Trim(), "winget.exe"); if (File.Exists(p)) return p; } catch { }
            }
            return null;
        }
    }

    const string Common = "--accept-source-agreements --disable-interactivity";

    /// <summary>Lists programs that have a newer version available.</summary>
    public static async Task<List<WingetPackage>> ListUpgradesAsync(CancellationToken ct)
    {
        var exe = Exe ?? throw new InvalidOperationException(
            "The Windows Package Manager (winget) isn't installed. Get \"App Installer\" from the Microsoft Store, then try again.");
        var (code, output) = await RunAsync(exe, $"upgrade --include-unknown {Common}", null, ct);
        var list = Parse(output);
        if (list.Count == 0 && code != 0 && !output.Contains("No installed package", StringComparison.OrdinalIgnoreCase)
            && !output.Contains("upgrades available", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("winget couldn't check for updates.\n\n" + LastLines(output, 6));
        return list;
    }

    /// <summary>Updates one package silently. Progress lines (download %, "Installing…") go to <paramref name="log"/>.</summary>
    public static async Task<WingetResult> UpgradeAsync(WingetPackage pkg, IProgress<string>? log, CancellationToken ct)
    {
        var exe = Exe ?? throw new InvalidOperationException("winget isn't installed.");
        var args = $"upgrade --id \"{pkg.Id}\" --exact --silent --include-unknown --accept-package-agreements {Common}";
        if (pkg.Source.Length > 0) args += $" --source \"{pkg.Source}\"";
        var (code, output) = await RunAsync(exe, args, log, ct);
        return new WingetResult(code, code == 0 ? "Updated" : Explain(code, output));
    }

    /// <summary>Turns winget's exit codes into something a person can act on.</summary>
    public static string Explain(int code, string output)
    {
        string msg = unchecked((uint)code) switch
        {
            0x8A15002B => "Already up to date",
            0x8A150011 => "Installer hash didn't match (the publisher changed the file) — try again later",
            0x8A15010C => "The program is open — close it and try again",
            0x8A150101 => "The program is open — close it and try again",
            0x8A150102 => "Another installation is running — try again in a minute",
            0x8A15010D => "A restart is needed before it can update",
            0x8A150109 => "Restart Windows to finish",
            0x8A150107 => "Not enough disk space",
            0x8A15010B => "Blocked by your organization's policy",
            0x8A150014 => "Couldn't reach the download (check your connection)",
            0x8A15000F => "winget's package data is out of date — try again",
            0x8A150077 => "winget can't find this package any more",
            0x8A15004F => "The installer type isn't supported for silent updates — update it from the program itself",
            0x8A150056 => "Needs to be uninstalled and reinstalled to change versions",
            0x8A150061 => "This version is pinned in winget",
            _ => "",
        };
        if (msg.Length > 0) return msg;
        var last = LastLines(output, 1);
        return last.Length > 0 ? last : $"Failed (code 0x{code:X8})";
    }

    /// <summary>Parses every table winget printed (it prints a second one for packages that need explicit targeting).</summary>
    public static List<WingetPackage> Parse(string output)
    {
        var lines = output.Replace("\r\n", "\n").Split('\n').Select(CleanLine).ToList();
        var result = new List<WingetPackage>();
        bool explicitOnly = false;

        for (int i = 1; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.Contains("explicit targeting", StringComparison.OrdinalIgnoreCase)) explicitOnly = true;
            if (!IsRule(line)) continue;

            var header = lines[i - 1];
            var starts = ColumnStarts(header);
            if (starts.Count < 4) continue; // expect Name, Id, Version, Available (+ Source)

            for (int j = i + 1; j < lines.Count; j++)
            {
                var row = lines[j];
                if (row.Trim().Length == 0 || IsSummary(row)) break;
                if (j + 1 < lines.Count && IsRule(lines[j + 1])) break; // next table's header

                string Col(int c)
                {
                    int s = Math.Min(starts[c], row.Length);
                    int e = c + 1 < starts.Count ? Math.Min(starts[c + 1], row.Length) : row.Length;
                    return e > s ? row[s..e].Trim() : "";
                }

                var id = Col(1);
                if (id.Length == 0 || id.Contains(' ')) continue;
                result.Add(new WingetPackage(Col(0), id, Col(2), Col(3), starts.Count > 4 ? Col(4) : "") { ExplicitOnly = explicitOnly });
            }
        }
        return result.DistinctBy(p => p.Id, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>winget redraws its spinner/progress bar with '\r'; keep only what was finally shown.</summary>
    static string CleanLine(string raw)
    {
        int cr = raw.TrimEnd('\r').LastIndexOf('\r');
        var s = cr >= 0 ? raw[(cr + 1)..] : raw;
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '\x1b') // skip VT escape sequences, just in case
            {
                i++;
                if (i < s.Length && s[i] == '[') while (i + 1 < s.Length && !char.IsLetter(s[i + 1])) i++;
                i++;
                continue;
            }
            if (s[i] >= ' ' || s[i] == '\t') sb.Append(s[i]);
        }
        return sb.ToString().TrimEnd();
    }

    static bool IsRule(string line) => line.Length >= 20 && line.Trim().All(c => c == '-');

    static bool IsSummary(string row) =>
        row.Contains("upgrades available", StringComparison.OrdinalIgnoreCase) ||
        row.Contains("upgrade available", StringComparison.OrdinalIgnoreCase) ||
        row.Contains("package(s)", StringComparison.OrdinalIgnoreCase) ||
        row.Contains("explicit targeting", StringComparison.OrdinalIgnoreCase);

    static List<int> ColumnStarts(string header)
    {
        var starts = new List<int>();
        for (int i = 0; i < header.Length; i++)
            if (header[i] != ' ' && (i == 0 || header[i - 1] == ' ')) starts.Add(i);
        return starts;
    }

    static string LastLines(string output, int n) =>
        string.Join("\n", output.Replace("\r\n", "\n").Split('\n').Select(CleanLine)
            .Where(l => l.Trim().Length > 1 && !l.Trim().All(c => "-\\|/█▒ ".Contains(c))).TakeLast(n)).Trim();

    static async Task<(int Code, string Output)> RunAsync(string exe, string args, IProgress<string>? log, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Couldn't start winget.");
        var all = new StringBuilder();
        var errTask = p.StandardError.ReadToEndAsync(ct);
        var buf = new char[512];
        var pending = new StringBuilder();
        try
        {
            int n;
            while ((n = await p.StandardOutput.ReadAsync(buf, ct)) > 0)
            {
                all.Append(buf, 0, n);
                if (log == null) continue;
                pending.Append(buf, 0, n);
                var text = pending.ToString();
                int cut = Math.Max(text.LastIndexOf('\n'), text.LastIndexOf('\r'));
                if (cut < 0) continue;
                // Report each redraw (progress bars redraw with '\r'), skipping the bare spinner frames.
                foreach (var l in text[..cut].Split('\n', '\r'))
                {
                    var c = CleanLine(l).Trim();
                    if (c.Length > 1 && !c.All(ch => "-\\|/ ".Contains(ch))) log.Report(c);
                }
                pending.Remove(0, cut + 1);
            }
            await p.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { }
            throw;
        }
        all.Append(await errTask);
        return (p.ExitCode, all.ToString());
    }
}
