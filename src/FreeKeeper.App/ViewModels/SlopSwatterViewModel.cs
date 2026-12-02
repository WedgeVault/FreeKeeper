using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using FreeKeeper.App.Services;
using FreeKeeper.App.Theme;
using FreeKeeper.Core.Blocking;
using FreeKeeper.Core.Swatter;
using FreeKeeper.Core.Util;

namespace FreeKeeper.App.ViewModels;

public sealed class SlopRow : ObservableObject
{
    public SlopItem Item { get; }
    public SlopRow(SlopItem item) { Item = item; }

    public string Group => Item.Group;
    public string Name => Item.Name;
    public string Description => Item.Description;
    public string? Warning => Item.Warning;
    public bool HasWarning => Item.Warning != null;
    public bool Recommended => Item.Recommended;
    public string ActionsText => string.Join("\n", Item.Actions());

    bool _checked, _present, _swatted;
    string _running = "", _launches = "";
    public bool IsChecked { get => _checked; set => Set(ref _checked, value); }
    public bool Present { get => _present; set => Set(ref _present, value); }
    public bool Swatted { get => _swatted; set { if (Set(ref _swatted, value)) OnPropertyChanged(nameof(StateText)); } }
    /// <summary>"msedge, Widgets" when any of its processes are running right now.</summary>
    public string Running { get => _running; set { if (Set(ref _running, value)) { OnPropertyChanged(nameof(IsRunning)); OnPropertyChanged(nameof(StateText)); } } }
    public bool IsRunning => Running.Length > 0;
    public string Launches { get => _launches; set { if (Set(ref _launches, value)) OnPropertyChanged(nameof(HasLaunches)); } }
    public bool HasLaunches => Launches.Length > 0;
    public string StateText => Swatted ? (IsRunning ? "Swatted (running now — allowed)" : "Swatted") : IsRunning ? "Running now" : Present ? "On this PC" : "Not found";
    public int Order => Swatted ? 2 : Present ? 0 : 3;
}

/// <summary>The Slop Swatter: find and shut down the stuff Windows, browsers and big vendors keep pushing.</summary>
public sealed class SlopSwatterViewModel : PageViewModel, IDevRun
{
    public override string NavLabel => "Slop Swatter";
    public override string Title => "Slop Swatter";
    public override string Subtitle => "Shut down the stuff that keeps pushing itself onto your PC: Edge, Copilot, updaters, licence checkers, ads-as-apps. Everything can be unswatted.";
    public override ImageSource Icon => Icons.Swatter;

    public ObservableCollection<SlopRow> Rows { get; } = [];
    public ICollectionView View { get; }

    bool _showAll;
    public bool ShowAll { get => _showAll; set { if (Set(ref _showAll, value)) View.Refresh(); } }

    SlopRow? _selected;
    public SlopRow? Selected { get => _selected; set => Set(ref _selected, value); }

    string _headline = "Looking for slop…", _detail = "";
    public string Headline { get => _headline; set => Set(ref _headline, value); }
    public string Detail { get => _detail; set => Set(ref _detail, value); }

    public ICommand SwatCommand { get; }
    public ICommand UnswatCommand { get; }
    public ICommand UsualSuspectsCommand { get; }
    public ICommand KillNowCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand UntickCommand { get; }

    SlopScan? _scan;
    bool _loaded;

    public SlopSwatterViewModel()
    {
        foreach (var i in SlopCatalog.All) Rows.Add(new SlopRow(i));
        View = new ListCollectionView(Rows);
        View.GroupDescriptions.Add(new PropertyGroupDescription(nameof(SlopRow.Group)));
        View.Filter = o => o is SlopRow r && (ShowAll || r.Present || r.Swatted);

        SwatCommand = new RelayCommand(() => Swat(Ticked().Where(r => !r.Swatted || r.IsRunning).ToList()), () => !IsBusy && Rows.Any(r => r.IsChecked));
        UnswatCommand = new RelayCommand(() => Unswat(Ticked().Where(r => r.Swatted).ToList()), () => !IsBusy && Rows.Any(r => r.IsChecked && r.Swatted));
        UsualSuspectsCommand = new RelayCommand(() =>
        {
            foreach (var r in Rows) r.IsChecked = r.Recommended && r.Present && !r.Swatted;
            Status = $"Ticked {Rows.Count(r => r.IsChecked)} usual suspects. Nothing changes until you press Swat.";
            CommandManager.InvalidateRequerySuggested();
        }, () => !IsBusy);
        UntickCommand = new RelayCommand(() => { foreach (var r in Rows) r.IsChecked = false; }, () => !IsBusy);
        KillNowCommand = new RelayCommand(() =>
        {
            var targets = Ticked().Where(r => r.IsRunning).ToList();
            if (targets.Count == 0 && Selected is { IsRunning: true } s) targets.Add(s);
            int n = targets.Sum(r => Swatter.KillNow(r.Item));
            Status = $"Ended {n} process{(n == 1 ? "" : "es")}. (They can start again unless you swat them.)";
            RefreshRunning();
        }, () => !IsBusy && (Rows.Any(r => r.IsChecked && r.IsRunning) || Selected?.IsRunning == true));
        RefreshCommand = new RelayCommand(Load, () => !IsBusy);
    }

    IEnumerable<SlopRow> Ticked() => Rows.Where(r => r.IsChecked && (r.Present || r.Swatted));

    public override void OnShown()
    {
        if (!_loaded) Load();
        else RefreshRunning();
    }

    public void DevRun(string? arg)
    {
        // Dev aid: wait for the scan, then tick the usual suspects (nothing is swatted).
        if (arg == "suspects")
            Fire(async () =>
            {
                while (!_loaded || IsBusy) await Task.Delay(200);
                UsualSuspectsCommand.Execute(null);
            });
    }

    void Load() => Guard(async () =>
    {
        _loaded = true;
        Headline = "Looking for slop…";
        Detail = "Checking programs, services, scheduled tasks, startup entries and Store apps.";
        Status = Headline;
        _scan = await Task.Run(Swatter.Scan);
        var state = Swatter.Load();
        var stats = Swatter.LaunchStats();
        foreach (var r in Rows)
        {
            r.Present = _scan.IsPresent(r.Item);
            r.Swatted = state.ContainsKey(r.Item.Id);
            r.Running = string.Join(", ", _scan.MatchRunning(r.Item));
            var hits = r.Item.Block.Select(b => stats.TryGetValue(b, out var s) ? s : default).Where(s => s.Count > 0).ToList();
            r.Launches = hits.Count == 0 ? "" :
                $"Stopped {hits.Sum(h => h.Count)} launch{(hits.Sum(h => h.Count) == 1 ? "" : "es")} in the last 30 days — last one {Ago(hits.Max(h => h.Last))}" +
                (hits.OrderBy(h => h.Last).Last().LastParent is { Length: > 0 } p ? $", started by {p}" : "");
        }
        Resort();
        Summarize();
    });

    void Resort()
    {
        using (View.DeferRefresh())
        {
            View.SortDescriptions.Clear();
            View.SortDescriptions.Add(new SortDescription(nameof(SlopRow.Order), ListSortDirection.Ascending));
        }
    }

    void RefreshRunning()
    {
        if (_scan == null) return;
        var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in System.Diagnostics.Process.GetProcesses()) using (p) { try { running.Add(p.ProcessName); } catch { } }
        _scan.Running.Clear();
        _scan.Running.UnionWith(running);
        foreach (var r in Rows) r.Running = string.Join(", ", _scan.MatchRunning(r.Item));
    }

    void Summarize()
    {
        int present = Rows.Count(r => r.Present && !r.Swatted), swatted = Rows.Count(r => r.Swatted);
        int launches = Swatter.LaunchStats().Values.Sum(v => v.Count);
        Headline = present == 0 ? "No slop left on this PC. Lovely." : $"{present} piece{(present == 1 ? "" : "s")} of slop found on this PC.";
        Detail = $"{swatted} swatted" + (launches > 0 ? $" · {launches} blocked launch{(launches == 1 ? "" : "es")} in the last 30 days" : "") +
                 ". Tick what you want gone and press Swat — or \"Tick the usual suspects\" for the safe picks.";
        Status = Headline;
    }

    void Swat(List<SlopRow> rows)
    {
        if (rows.Count == 0) { Dialogs.Info("Tick something that's on this PC first."); return; }
        if (!Shell.IsAdmin) { Dialogs.Warn("Swatting changes services, tasks and policies, so FreeKeeper needs to run as administrator. Restart FreeKeeper and say Yes to the Windows prompt."); return; }
        var warnings = rows.Where(r => r.HasWarning).Select(r => $"•  {r.Name}: {r.Warning}").ToList();
        var running = rows.Where(r => r.IsRunning).Select(r => r.Running).ToList();
        var apps = rows.Where(r => r.Item.StoreApps.Length > 0).Select(r => r.Name).ToList();
        var msg = $"Swat {(rows.Count == 1 ? rows[0].Name : $"these {rows.Count} things")}?\n\n" +
                  (rows.Count > 1 ? string.Join("\n", rows.Take(14).Select(r => "•  " + r.Name)) + (rows.Count > 14 ? $"\n…and {rows.Count - 14} more" : "") + "\n\n" : "") +
                  (running.Count > 0 ? $"These will be closed now: {string.Join(", ", running)}.\n\n" : "") +
                  (apps.Count > 0 ? "Apps are removed for your account (reinstall any time from the Microsoft Store).\n\n" : "") +
                  (warnings.Count > 0 ? "Worth knowing:\n" + string.Join("\n", warnings) + "\n\n" : "") +
                  "Everything else can be put back with Unswat, and settings are backed up in History first.";
        if (!Dialogs.Confirm(msg, "Swat", "Cancel", kind: warnings.Count > 0 ? DialogKind.Warning : DialogKind.Question)) return;

        Guard(async () =>
        {
            var problems = new List<string>();
            int i = 0;
            var exe = Environment.ProcessPath!;
            foreach (var r in rows)
            {
                Status = $"Swatting {r.Name}… ({++i} of {rows.Count})";
                var res = await Task.Run(() => Swatter.Swat(r.Item, _scan!, exe));
                problems.AddRange(res.Problems.Select(p => $"{r.Name}: {p}"));
                r.IsChecked = false;
            }
            _scan = await Task.Run(Swatter.Scan);
            await Reload();
            Status = $"Swatted {rows.Count}." + (problems.Count > 0 ? $" {problems.Count} part(s) didn't work." : "");
            if (problems.Count > 0) Dialogs.Warn("Mostly done, but some parts didn't work:\n\n" + string.Join("\n", problems.Take(12)));
        });
    }

    void Unswat(List<SlopRow> rows)
    {
        if (rows.Count == 0) return;
        if (!Shell.IsAdmin) { Dialogs.Warn("Unswatting needs FreeKeeper to run as administrator."); return; }
        if (!Dialogs.Confirm($"Put back {(rows.Count == 1 ? rows[0].Name : $"these {rows.Count} things")}? Services, tasks, startup entries, settings and launch blocks go back to how they were.",
                "Unswat", "Cancel")) return;
        Guard(async () =>
        {
            var problems = new List<string>();
            foreach (var r in rows)
            {
                Status = $"Unswatting {r.Name}…";
                var res = await Task.Run(() => Swatter.Unswat(r.Item, _scan!));
                problems.AddRange(res.Problems);
                r.IsChecked = false;
            }
            _scan = await Task.Run(Swatter.Scan);
            await Reload();
            if (problems.Count > 0) Dialogs.Info(string.Join("\n\n", problems.Distinct().Take(10)));
        });
    }

    Task Reload()
    {
        var state = Swatter.Load();
        foreach (var r in Rows)
        {
            r.Present = _scan!.IsPresent(r.Item);
            r.Swatted = state.ContainsKey(r.Item.Id);
            r.Running = string.Join(", ", _scan.MatchRunning(r.Item));
        }
        Resort();
        Summarize();
        return Task.CompletedTask;
    }

    static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        return d.TotalMinutes < 2 ? "just now" : d.TotalHours < 1 ? $"{(int)d.TotalMinutes} min ago" : d.TotalDays < 1 ? $"{(int)d.TotalHours} h ago" : $"{t:ddd d MMM}";
    }
}
