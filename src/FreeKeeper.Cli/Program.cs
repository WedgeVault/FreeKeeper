using FreeKeeper.Core.Cleaning;
using FreeKeeper.Core.Updates;
using FreeKeeper.Core.Util;

// freekeeper-cli: FreeKeeper's cleaner and updater for scripts and terminals. Uses the same rules and ticks as the app.
var cmd = args.Length > 0 ? args[0].ToLowerInvariant().TrimStart('-', '/') : "help";
string? Opt(string name)
{
    int i = Array.FindIndex(args, a => a.Equals("--" + name, StringComparison.OrdinalIgnoreCase));
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}
bool Flag(string name) => args.Any(a => a.Equals("--" + name, StringComparison.OrdinalIgnoreCase));
Console.OutputEncoding = System.Text.Encoding.UTF8;

try
{
    switch (cmd)
    {
        case "analyze":
        case "clean":
        {
            bool measure = cmd == "analyze";
            var only = Opt("rules")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (!measure && !Shell.IsAdmin) Console.WriteLine("Note: not running as administrator, so Windows' own temp folders are skipped.");
            Console.WriteLine(measure ? "Analyzing…" : "Cleaning…");
            var o = HeadlessClean.Run(measure, scheduled: false, Flag("verbose") ? Console.WriteLine : null, only);
            foreach (var r in o.Results.Where(r => r.Files > 0).OrderByDescending(r => r.Bytes))
                Console.WriteLine($"  {Format.Bytes(r.Bytes),10}  {r.Files,8:N0} files  {r.Rule.Group} – {r.Rule.Name}");
            if (o.SkippedApps.Count > 0)
                Console.WriteLine((measure ? "Open right now (would be skipped): " : "Skipped because they're open: ") + string.Join(", ", o.SkippedApps));
            Console.WriteLine(measure ? $"{Format.Bytes(o.Bytes)} can be removed ({o.Files:N0} files)."
                                      : $"{Format.Bytes(o.Bytes)} removed ({o.Files:N0} files){(o.Skipped > 0 ? $", {o.Skipped:N0} in use and left alone" : "")}.");
            return 0;
        }
        case "rules":
        {
            var (chk, keep, wa) = CleanPrefs.Read();
            foreach (var g in RuleCatalog.All(wa).Where(r => r.IsDetected()).GroupBy(r => r.Category))
            {
                Console.WriteLine(g.Key);
                foreach (var r in g)
                    Console.WriteLine($"  [{((chk?.Contains(r.Id) ?? r.DefaultOn) ? "x" : " ")}] {r.Id,-28} {r.Group} – {r.Name}");
            }
            if (keep.Count > 0) Console.WriteLine($"Cookie keep-list: {string.Join(", ", keep)}");
            return 0;
        }
        case "updates":
        {
            Console.WriteLine("Asking winget for updates…");
            var list = await Winget.ListUpgradesAsync(default);
            if (list.Count == 0) { Console.WriteLine("Everything is up to date."); return 0; }
            int w = Math.Min(48, list.Max(p => p.Name.Length));
            foreach (var p in list)
                Console.WriteLine($"  {Trim(p.Name, w).PadRight(w)}  {p.Version,-18} → {p.Available,-18} {p.Id}");
            Console.WriteLine($"{list.Count} updates available. Update one with:  freekeeper-cli update <Id>   or all with:  freekeeper-cli update --all");
            return 0;
        }
        case "update":
        {
            var list = await Winget.ListUpgradesAsync(default);
            var targets = Flag("all") ? list.Where(p => !p.ExplicitOnly && !p.Truncated).ToList()
                : list.Where(p => args.Skip(1).Any(a => a.Equals(p.Id, StringComparison.OrdinalIgnoreCase))).ToList();
            if (targets.Count == 0) { Console.WriteLine("Nothing to update (give a package Id from 'freekeeper-cli updates', or --all)."); return 1; }
            int failed = 0;
            foreach (var p in targets)
            {
                Console.WriteLine($"Updating {p.Name} {p.Version} → {p.Available}…");
                var r = await Winget.UpgradeAsync(p, null, default);
                Console.WriteLine("  " + r.Message);
                if (!r.Ok) failed++;
                else FreeKeeper.Core.History.ActionLog.Add("Updates", $"Updated {p.Name} {p.Version} → {p.Available} (command line)");
            }
            return failed == 0 ? 0 : 2;
        }
        case "schedule":
        {
            var s = CleanScheduler.Get();
            Console.WriteLine(s == null ? "No scheduled clean. Set one up in FreeKeeper → Options → Cleaning."
                : $"{s.Describe()} (next: {CleanScheduler.NextRun(s):ddd d MMM HH:mm}){(CleanScheduler.IsEnabled() ? "" : " — currently disabled in Task Scheduler")}");
            return 0;
        }
        default:
            Console.WriteLine("""
                freekeeper-cli — FreeKeeper from the command line (uses the same ticks as the Cleaner page)

                  freekeeper-cli analyze [--rules id,id] [--verbose]   show what would be cleaned
                  freekeeper-cli clean   [--rules id,id] [--verbose]   clean it (programs that are open are skipped)
                  freekeeper-cli rules                                 list rule ids and which are ticked
                  freekeeper-cli updates                               list programs with updates (winget)
                  freekeeper-cli update <Id> [<Id>…] | --all           update them silently
                  freekeeper-cli schedule                              show the scheduled clean

                Run from an administrator terminal to clean Windows' own temp folders too.
                """);
            return cmd == "help" ? 0 : 1;
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

static string Trim(string s, int w) => s.Length <= w ? s : s[..(w - 1)] + "…";
