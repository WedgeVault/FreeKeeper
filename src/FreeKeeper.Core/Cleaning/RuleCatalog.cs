using FreeKeeper.Core.Util;

namespace FreeKeeper.Core.Cleaning;

/// <summary>Built-in cleaning rules. Conservative: anything that costs you something is off by default.</summary>
public static class RuleCatalog
{
    const string Sys = "System", Web = "Browsers", Apps = "Applications";
    const string L = "%LOCALAPPDATA%", R = "%APPDATA%", W = "%SystemRoot%", PD = "%ProgramData%";

    static CleanPath P(string path, string pattern = "*", bool recurse = true, int age = 0) =>
        new() { Path = path, Pattern = pattern, Recurse = recurse, MinAgeHours = age };

    const string CookieWarning = "You'll be signed out of websites — except the ones on your cookie keep-list (Options → Cleaning).";

    /// <summary>Every browser's cookie databases (for the keep-list picker).</summary>
    public static IEnumerable<(string Browser, string[] Dbs, CookieCleaner.Store Store)> CookieDatabases()
    {
        (string, string, bool)[] chromium =
        [
            ("Microsoft Edge", $@"{L}\Microsoft\Edge\User Data", false), ("Google Chrome", $@"{L}\Google\Chrome\User Data", false),
            ("Brave", $@"{L}\BraveSoftware\Brave-Browser\User Data", false), ("Vivaldi", $@"{L}\Vivaldi\User Data", false),
            ("Opera", $@"{R}\Opera Software\Opera Stable", true), ("Opera GX", $@"{R}\Opera Software\Opera GX Stable", true),
        ];
        foreach (var (name, data, root) in chromium)
        {
            var prof = root ? data : data + @"\*";
            yield return (name, [$@"{prof}\Network\Cookies", $@"{prof}\Cookies"], CookieCleaner.Chromium);
        }
        yield return ("Mozilla Firefox", [$@"{R}\Mozilla\Firefox\Profiles\*\cookies.sqlite"], CookieCleaner.Firefox);
    }

    public static List<CleanRule> All(bool includeWinApp2 = true)
    {
        var rules = new List<CleanRule>();
        rules.AddRange(SystemRules());
        rules.AddRange(BrowserRules());
        rules.AddRange(AppRules());
        if (includeWinApp2)
        {
            var ids = rules.Select(r => r.Id).ToHashSet();
            rules.AddRange(WinApp2.Load().Where(r => ids.Add(r.Id)));
        }
        return rules;
    }

    static IEnumerable<CleanRule> SystemRules()
    {
        const string g = "Windows";
        yield return new() { Id = "sys.temp", Category = Sys, Group = g, Name = "Temporary files",
            Paths = [P("%TEMP%", age: 24), P($@"{W}\Temp", age: 24)] };
        yield return new() { Id = "sys.recycle", Category = Sys, Group = g, Name = "Empty Recycle Bin",
            MeasureSpecial = RecycleBin.Measure, CleanSpecial = RecycleBin.Empty };
        yield return new() { Id = "sys.inetcache", Category = Sys, Group = g, Name = "Internet cache (WinINet)",
            Paths = [P($@"{L}\Microsoft\Windows\INetCache")] };
        yield return new() { Id = "sys.wer", Category = Sys, Group = g, Name = "Windows error reports",
            Paths = [P($@"{PD}\Microsoft\Windows\WER\ReportArchive"), P($@"{PD}\Microsoft\Windows\WER\ReportQueue"),
                     P($@"{PD}\Microsoft\Windows\WER\Temp"), P($@"{L}\Microsoft\Windows\WER\ReportArchive"),
                     P($@"{L}\Microsoft\Windows\WER\ReportQueue")] };
        yield return new() { Id = "sys.dumps", Category = Sys, Group = g, Name = "Memory dumps",
            Paths = [P($@"{W}\Minidump"), P(W, "MEMORY.DMP", recurse: false), P($@"{L}\CrashDumps")] };
        yield return new() { Id = "sys.logs", Category = Sys, Group = g, Name = "Windows log files",
            Paths = [P($@"{W}\Logs", "*.log", age: 72)] };
        yield return new() { Id = "sys.do", Category = Sys, Group = g, Name = "Delivery Optimization cache",
            Paths = [P($@"{W}\ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache")] };
        yield return new() { Id = "sys.dx", Category = Sys, Group = g, Name = "DirectX shader cache",
            Paths = [P($@"{L}\D3DSCache")] };

        const string a = "Advanced";
        yield return new() { Id = "sys.thumbs", Category = Sys, Group = a, Name = "Thumbnail cache", DefaultOn = false,
            Warning = "Explorer will rebuild thumbnails, so folders full of pictures load slowly for a while.",
            Paths = [P($@"{L}\Microsoft\Windows\Explorer", "thumbcache_*.db|iconcache_*.db", recurse: false)] };
        yield return new() { Id = "sys.wu", Category = Sys, Group = a, Name = "Windows Update downloads", DefaultOn = false,
            Warning = "Updates that haven't finished installing will be downloaded again.",
            Paths = [P($@"{W}\SoftwareDistribution\Download", age: 24)] };
        yield return new() { Id = "sys.gpu", Category = Sys, Group = a, Name = "GPU driver shader caches", DefaultOn = false,
            Warning = "Games may stutter the first time you play them again while shaders rebuild.",
            Paths = [P($@"{L}\NVIDIA\DXCache"), P($@"{L}\NVIDIA\GLCache"), P($@"{PD}\NVIDIA Corporation\NV_Cache"),
                     P($@"{L}\AMD\DxCache"), P($@"{L}\AMD\DxcCache"), P($@"{L}\AMD\GLCache"), P($@"{L}\AMD\VkCache"),
                     P($@"{L}\Intel\ShaderCache")] };
        yield return new() { Id = "sys.recent", Category = Sys, Group = a, Name = "Recent documents list", DefaultOn = false,
            Paths = [P($@"{R}\Microsoft\Windows\Recent", "*.lnk", recurse: false)] };
        yield return new() { Id = "sys.jumplists", Category = Sys, Group = a, Name = "Taskbar jump lists", DefaultOn = false,
            Warning = "Pinned items inside jump lists will be cleared too.",
            Paths = [P($@"{R}\Microsoft\Windows\Recent\AutomaticDestinations"), P($@"{R}\Microsoft\Windows\Recent\CustomDestinations")] };
    }

    static IEnumerable<CleanRule> BrowserRules()
    {
        foreach (var r in Chromium("edge", "Microsoft Edge", $@"{L}\Microsoft\Edge\User Data", ["msedge"])) yield return r;
        foreach (var r in Chromium("chrome", "Google Chrome", $@"{L}\Google\Chrome\User Data", ["chrome"])) yield return r;
        foreach (var r in Chromium("brave", "Brave", $@"{L}\BraveSoftware\Brave-Browser\User Data", ["brave"])) yield return r;
        foreach (var r in Chromium("vivaldi", "Vivaldi", $@"{L}\Vivaldi\User Data", ["vivaldi"])) yield return r;
        foreach (var r in Chromium("opera", "Opera", $@"{R}\Opera Software\Opera Stable", ["opera"], profileIsRoot: true,
                     cacheRoot: $@"{L}\Opera Software\Opera Stable")) yield return r;
        foreach (var r in Chromium("operagx", "Opera GX", $@"{R}\Opera Software\Opera GX Stable", ["opera"], profileIsRoot: true,
                     cacheRoot: $@"{L}\Opera Software\Opera GX Stable")) yield return r;

        // Firefox keeps caches in Local and profile data in Roaming.
        const string ff = "Mozilla Firefox";
        string fl = $@"{L}\Mozilla\Firefox\Profiles\*", fr = $@"{R}\Mozilla\Firefox\Profiles\*";
        string[] detect = [$@"{R}\Mozilla\Firefox\Profiles"];
        yield return new() { Id = "firefox.cache", Category = Web, Group = ff, Name = "Internet cache", Processes = ["firefox"], DetectPaths = detect,
            Paths = [P($@"{fl}\cache2"), P($@"{fl}\startupCache"), P($@"{fl}\thumbnails"), P($@"{fl}\jumpListCache")] };
        string[] ffDbs = [$@"{fr}\cookies.sqlite"];
        yield return new() { Id = "firefox.cookies", Category = Web, Group = ff, Name = "Cookies", DefaultOn = false, Processes = ["firefox"], DetectPaths = detect,
            Warning = CookieWarning,
            MeasureSpecial = () => CookieCleaner.Run(ffDbs, CookieCleaner.Firefox, delete: false),
            CleanSpecial = () => CookieCleaner.Run(ffDbs, CookieCleaner.Firefox, delete: true) };
        yield return new() { Id = "firefox.session", Category = Web, Group = ff, Name = "Session (open tabs)", DefaultOn = false, Processes = ["firefox"], DetectPaths = detect,
            Warning = "Firefox won't be able to restore your previous tabs.",
            Paths = [P(fr, "sessionstore.jsonlz4", recurse: false), P($@"{fr}\sessionstore-backups")] };
        yield return new() { Id = "firefox.crash", Category = Web, Group = ff, Name = "Crash reports", Processes = ["firefox"], DetectPaths = detect,
            Paths = [P($@"{R}\Mozilla\Firefox\Crash Reports\pending"), P($@"{R}\Mozilla\Firefox\Crash Reports\submitted")] };
    }

    static IEnumerable<CleanRule> Chromium(string key, string friendly, string userData, string[] procs,
        bool profileIsRoot = false, string? cacheRoot = null)
    {
        string prof = profileIsRoot ? userData : userData + @"\*";
        string cprof = cacheRoot ?? prof;
        string[] detect = [userData];
        string[] dbs = [$@"{prof}\Network\Cookies", $@"{prof}\Cookies"];

        yield return new()
        {
            Id = $"{key}.cache", Category = Web, Group = friendly, Name = "Internet cache", Processes = procs, DetectPaths = detect,
            Paths = [P($@"{cprof}\Cache"), P($@"{cprof}\Code Cache"), P($@"{cprof}\GPUCache"),
                     P($@"{prof}\Code Cache"), P($@"{prof}\GPUCache"),
                     P($@"{prof}\Service Worker\CacheStorage"), P($@"{prof}\Service Worker\ScriptCache"),
                     P($@"{userData}\ShaderCache"), P($@"{userData}\GrShaderCache"), P($@"{userData}\GraphiteDawnCache")],
        };
        yield return new()
        {
            Id = $"{key}.history", Category = Web, Group = friendly, Name = "History", DefaultOn = false, Processes = procs, DetectPaths = detect,
            Paths = [P(prof, "History|History-journal|Visited Links|Top Sites|Top Sites-journal|Shortcuts|Shortcuts-journal", recurse: false)],
        };
        yield return new()
        {
            Id = $"{key}.cookies", Category = Web, Group = friendly, Name = "Cookies", DefaultOn = false, Processes = procs, DetectPaths = detect,
            Warning = CookieWarning,
            MeasureSpecial = () => CookieCleaner.Run(dbs, CookieCleaner.Chromium, delete: false),
            CleanSpecial = () => CookieCleaner.Run(dbs, CookieCleaner.Chromium, delete: true),
        };
        yield return new()
        {
            Id = $"{key}.session", Category = Web, Group = friendly, Name = "Session (open tabs)", DefaultOn = false, Processes = procs, DetectPaths = detect,
            Warning = "The browser won't be able to restore your previous tabs.",
            Paths = [P($@"{prof}\Sessions"), P(prof, "Current Session|Current Tabs|Last Session|Last Tabs", recurse: false)],
        };
    }

    static IEnumerable<CleanRule> AppRules()
    {
        CleanRule App(string id, string group, string name, string detect, string[] procs, params CleanPath[] paths) =>
            new() { Id = id, Category = Apps, Group = group, Name = name, DetectPaths = [detect], Processes = procs, Paths = [.. paths] };

        yield return App("discord.cache", "Discord", "Cache", $@"{R}\discord", ["Discord"],
            P($@"{R}\discord\Cache"), P($@"{R}\discord\Code Cache"), P($@"{R}\discord\GPUCache"));
        yield return App("spotify.cache", "Spotify", "Offline cache", $@"{L}\Spotify", ["Spotify"],
            P($@"{L}\Spotify\Data"), P($@"{L}\Spotify\Browser\Cache"));
        yield return App("steam.web", "Steam", "Web browser cache", $@"{L}\Steam", ["steam", "steamwebhelper"],
            P($@"{L}\Steam\htmlcache"));
        yield return App("epic.web", "Epic Games Launcher", "Web cache & logs", $@"{L}\EpicGamesLauncher", ["EpicGamesLauncher", "EpicWebHelper"],
            P($@"{L}\EpicGamesLauncher\Saved\webcache*"), P($@"{L}\EpicGamesLauncher\Saved\Logs"));
        yield return App("bnet.cache", "Battle.net", "Cache", $@"{L}\Battle.net", ["Battle.net"],
            P($@"{L}\Battle.net\Cache"), P($@"{L}\Battle.net\BrowserCaches"));
        yield return App("vscode.cache", "Visual Studio Code", "Cache & logs", $@"{R}\Code", ["Code"],
            P($@"{R}\Code\Cache"), P($@"{R}\Code\CachedData"), P($@"{R}\Code\Code Cache"), P($@"{R}\Code\GPUCache"), P($@"{R}\Code\logs"));
        yield return App("slack.cache", "Slack", "Cache", $@"{R}\Slack", ["slack"],
            P($@"{R}\Slack\Cache"), P($@"{R}\Slack\Code Cache"), P($@"{R}\Slack\GPUCache"), P($@"{R}\Slack\Service Worker\CacheStorage"));
        yield return App("teams.cache", "Microsoft Teams", "Cache", $@"{L}\Packages\MSTeams_8wekyb3d8bbwe", ["ms-teams"],
            P($@"{L}\Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView\*\Cache"),
            P($@"{L}\Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView\*\Code Cache"),
            P($@"{L}\Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView\*\GPUCache"));
        yield return App("obs.logs", "OBS Studio", "Logs & crash reports", $@"{R}\obs-studio", ["obs64"],
            P($@"{R}\obs-studio\logs"), P($@"{R}\obs-studio\crashes"));
        yield return App("java.cache", "Java", "Deployment cache", @"%USERPROFILE%\AppData\LocalLow\Sun\Java", ["javaw", "java"],
            P(@"%USERPROFILE%\AppData\LocalLow\Sun\Java\Deployment\cache"));

        // Developer caches: safe, but cost a re-download — off by default.
        CleanRule Dev(string id, string name, string path) => new()
        {
            Id = id, Category = Apps, Group = "Developer tools", Name = name, DefaultOn = false, DetectPaths = [path], Paths = [P(path)],
            Warning = "Packages will be downloaded again the next time a project needs them.",
        };
        yield return Dev("dev.nuget", "NuGet HTTP cache", $@"{L}\NuGet\v3-cache");
        yield return Dev("dev.npm", "npm cache", $@"{L}\npm-cache\_cacache");
        yield return Dev("dev.pip", "pip cache", $@"{L}\pip\cache");
    }
}

/// <summary>Recycle Bin across all drives.</summary>
public static class RecycleBin
{
    public static CleanMeasure Measure()
    {
        var info = new Native.SHQUERYRBINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.SHQUERYRBINFO>() };
        return Native.SHQueryRecycleBinW(null, ref info) == 0 ? new(info.i64Size, (int)info.i64NumItems) : default;
    }

    public static CleanMeasure Empty()
    {
        var before = Measure();
        if (before.Files == 0) return default;
        // NOCONFIRMATION | NOPROGRESSUI | NOSOUND
        Native.SHEmptyRecycleBinW(IntPtr.Zero, null, 0x1 | 0x2 | 0x4);
        return before;
    }
}
