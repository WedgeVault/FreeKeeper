using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using FreeKeeper.Core.History;

namespace FreeKeeper.Core.Privacy;

/// <summary>One mapping line, e.g. "0.0.0.0 ads.example.com  # note". Disabled = commented out with '#'.</summary>
public sealed class HostsEntry
{
    string _orig = "";
    internal void MarkClean() => _orig = Render(this);
    /// <summary>Edited since it was read (so it gets rewritten; untouched lines are kept exactly as they were).</summary>
    public bool IsChanged => Render(this) != _orig;
    static string Render(HostsEntry e) => HostsFile.Render(e);

    public bool Enabled { get; set; } = true;
    public string Address { get; set; } = "0.0.0.0";
    public string Hosts { get; set; } = "";
    public string Comment { get; set; } = "";
}

/// <summary>A line of the hosts file: an entry, or anything else kept exactly as written.</summary>
public sealed class HostsLine
{
    public HostsEntry? Entry { get; init; }
    public string Raw { get; init; } = "";
}

public sealed record BlockList(string Name, string Url, string Description);

/// <summary>
/// The Windows hosts file, with toggles. Lines FreeKeeper doesn't understand are kept byte-for-byte.
/// An imported blocklist lives in one marked section that FreeKeeper manages as a whole.
/// </summary>
public sealed class HostsFile
{
    public static string DefaultPath => Path.Combine(Environment.SystemDirectory, @"drivers\etc\hosts");
    const string BeginMark = "# >>> FreeKeeper blocklist";
    const string EndMark = "# <<< FreeKeeper blocklist <<<";

    public static readonly BlockList[] KnownLists =
    [
        new("StevenBlack unified hosts", "https://raw.githubusercontent.com/StevenBlack/hosts/master/hosts",
            "Ads and malware domains, merged from several well-known lists (about 80,000 domains)."),
        new("StevenBlack + fake news + gambling", "https://raw.githubusercontent.com/StevenBlack/hosts/master/alternates/fakenews-gambling/hosts",
            "The unified list plus fake-news and gambling sites."),
        new("AdAway", "https://adaway.org/hosts.txt", "A smaller list focused on mobile and web ads (about 6,500 domains)."),
    ];

    public string FilePath { get; }
    public List<HostsLine> Lines { get; } = [];
    /// <summary>The managed blocklist's domains (empty when there's none).</summary>
    public List<string> BlockListDomains { get; } = [];
    public string BlockListInfo { get; set; } = "";
    int _blockAt = -1;

    HostsFile(string path) => FilePath = path;

    public IEnumerable<HostsEntry> Entries => Lines.Where(l => l.Entry != null).Select(l => l.Entry!);

    public static HostsFile Load(string? path = null)
    {
        var f = new HostsFile(path ?? DefaultPath);
        var text = File.Exists(f.FilePath) ? File.ReadAllText(f.FilePath) : "";
        bool inBlock = false;
        foreach (var raw in text.Replace("\r\n", "\n").TrimEnd('\n').Split('\n'))
        {
            if (raw.StartsWith(BeginMark, StringComparison.Ordinal))
            {
                inBlock = true;
                f._blockAt = f.Lines.Count;
                f.BlockListInfo = raw[BeginMark.Length..].Trim().TrimStart(':').Trim().TrimEnd('>').Trim();
                continue;
            }
            if (inBlock)
            {
                if (raw.StartsWith(EndMark, StringComparison.Ordinal)) { inBlock = false; continue; }
                var e = ParseEntry(raw);
                if (e != null) f.BlockListDomains.Add(e.Hosts);
                continue;
            }
            f.Lines.Add(ParseEntry(raw) is { } entry ? new HostsLine { Entry = entry, Raw = raw } : new HostsLine { Raw = raw });
        }
        return f;
    }

    /// <summary>Parses "addr host [host…] [# comment]", or the same commented out. Null for anything else.</summary>
    public static HostsEntry? ParseEntry(string raw)
    {
        var line = raw.Trim();
        bool enabled = true;
        if (line.StartsWith('#'))
        {
            enabled = false;
            line = line.TrimStart('#').Trim();
        }
        string comment = "";
        int hash = line.IndexOf('#');
        if (hash >= 0) { comment = line[(hash + 1)..].Trim(); line = line[..hash].Trim(); }
        var parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !IsAddress(parts[0])) return null;
        if (!parts.Skip(1).All(IsHostName)) return null; // a commented-out sentence that happens to start with a number
        var e = new HostsEntry { Enabled = enabled, Address = parts[0], Hosts = string.Join(' ', parts.Skip(1)), Comment = comment };
        e.MarkClean();
        return e;
    }

    /// <summary>A full IPv4 (a.b.c.d) or IPv6 address — not the shorthand forms like "1" that IPAddress also accepts.</summary>
    public static bool IsAddress(string s) =>
        IPAddress.TryParse(s, out var ip) && (s.Contains(':') || (s.Count(c => c == '.') == 3 && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork));

    public static bool IsHostName(string s) =>
        s.Length is > 0 and < 254 && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') && !s.StartsWith('.') && !s.StartsWith('-');

    public static string Render(HostsEntry e)
    {
        var line = $"{e.Address}\t{e.Hosts}" + (e.Comment.Length > 0 ? $"\t# {e.Comment}" : "");
        return e.Enabled ? line : "# " + line;
    }

    public string RenderAll()
    {
        var sb = new StringBuilder();
        for (int i = 0; i <= Lines.Count; i++)
        {
            if (i == (_blockAt < 0 ? Lines.Count : _blockAt) && BlockListDomains.Count > 0)
            {
                sb.Append(BeginMark).Append(": ").Append(BlockListInfo).Append(" >>>\r\n");
                sb.Append("# Managed by FreeKeeper — change it from FreeKeeper's Privacy page.\r\n");
                foreach (var d in BlockListDomains) sb.Append("0.0.0.0 ").Append(d).Append("\r\n");
                sb.Append(EndMark).Append("\r\n");
            }
            if (i == Lines.Count) break;
            var l = Lines[i];
            sb.Append(l.Entry != null && (l.Entry.IsChanged || l.Raw.Length == 0) ? Render(l.Entry) : l.Raw).Append("\r\n");
        }
        return sb.ToString();
    }

    public void SetBlockList(string info, IEnumerable<string> domains)
    {
        BlockListDomains.Clear();
        BlockListDomains.AddRange(domains);
        BlockListInfo = info;
        if (_blockAt < 0) _blockAt = Lines.Count;
    }

    public void ClearBlockList()
    {
        BlockListDomains.Clear();
        BlockListInfo = "";
    }

    /// <summary>Writes the file (old copy saved to FreeKeeper's backups first) and flushes the DNS cache.</summary>
    public string Save(string what)
    {
        Directory.CreateDirectory(ActionLog.BackupDir);
        var backup = Path.Combine(ActionLog.BackupDir, $"{DateTime.Now:yyyyMMdd-HHmmss-fff} hosts.bak");
        if (File.Exists(FilePath)) File.Copy(FilePath, backup, overwrite: true);
        else File.WriteAllText(backup, "");

        var tmp = FilePath + ".freekeeper-tmp";
        File.WriteAllText(tmp, RenderAll(), new UTF8Encoding(false));
        // Keep the file's existing permissions/attributes: copy over it rather than replacing it.
        var attrs = File.Exists(FilePath) ? File.GetAttributes(FilePath) : FileAttributes.Normal;
        if ((attrs & FileAttributes.ReadOnly) != 0) File.SetAttributes(FilePath, attrs & ~FileAttributes.ReadOnly);
        File.Copy(tmp, FilePath, overwrite: true);
        File.Delete(tmp);
        if ((attrs & FileAttributes.ReadOnly) != 0) File.SetAttributes(FilePath, attrs);

        FlushDns();
        ActionLog.Add("Privacy", $"Hosts file: {what}", backup, "file|" + FilePath);
        return backup;
    }

    /// <summary>Restores a hosts backup made by Save (History's "Restore").</summary>
    public static bool Restore(string backup, string target)
    {
        try
        {
            File.Copy(backup, target, overwrite: true);
            FlushDns();
            return true;
        }
        catch { return false; }
    }

    /// <summary>Downloads a list in hosts format and returns its blocked domains.</summary>
    public static async Task<List<string>> DownloadAsync(string url, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(FreeKeeper.Core.Util.AppInfo.UserAgent);
        var text = await http.GetStringAsync(url, ct);
        var list = ParseBlockList(text);
        if (list.Count < 50) throw new InvalidDataException("That download doesn't look like a hosts blocklist.");
        return list;
    }

    static readonly HashSet<string> Never = new(StringComparer.OrdinalIgnoreCase)
    {
        "localhost", "localhost.localdomain", "local", "broadcasthost", "ip6-localhost", "ip6-loopback", "0.0.0.0",
        "ip6-localnet", "ip6-mcastprefix", "ip6-allnodes", "ip6-allrouters", "ip6-allhosts",
    };

    /// <summary>Blocked domains from hosts-format text ("0.0.0.0 x" / "127.0.0.1 x"), or plain one-domain-per-line lists.</summary>
    public static List<string> ParseBlockList(string text)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            int hash = line.IndexOf('#');
            if (hash >= 0) line = line[..hash].Trim();
            if (line.Length == 0) continue;
            var parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            IEnumerable<string> hosts = parts.Length >= 2 && (parts[0] is "0.0.0.0" or "127.0.0.1" or "::" or "::1") ? parts.Skip(1)
                : parts.Length == 1 && parts[0].Contains('.') ? parts : [];
            foreach (var h in hosts)
                if (IsHostName(h) && h.Contains('.') && !Never.Contains(h) && set.Add(h)) list.Add(h.ToLowerInvariant());
        }
        return list;
    }

    [DllImport("dnsapi.dll")] static extern bool DnsFlushResolverCache();

    public static void FlushDns()
    {
        try { DnsFlushResolverCache(); } catch { }
    }
}
