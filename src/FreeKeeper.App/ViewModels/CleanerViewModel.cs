using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Input;
using System.Windows.Media;
using FreeKeeper.App.Services;
using FreeKeeper.App.Theme;
using FreeKeeper.Core.Cleaning;
using FreeKeeper.Core.History;
using FreeKeeper.Core.Util;
using Microsoft.Win32;

namespace FreeKeeper.App.ViewModels;

public sealed class RuleNode : ObservableObject
{
    public CleanRule Rule { get; }
    public RuleGroupNode Group { get; }
    public string Name => Rule.Name;
    public string? Warning => Rule.Warning;
    bool _checked, _warned;

    public RuleNode(CleanRule rule, RuleGroupNode group, bool isChecked)
    {
        Rule = rule;
        Group = group;
        _checked = isChecked;
    }

    public bool IsChecked
    {
        get => _checked;
        set
        {
            if (!Set(ref _checked, value)) return;
            if (value && Rule.Warning != null && !Group.Bulk && !_warned)
            {
                _warned = true;
                Dialogs.Warn($"{Rule.Group} – {Rule.Name}\n\n{Rule.Warning}");
            }
            Group.ChildChanged();
        }
    }
}

public sealed class RuleGroupNode : ObservableObject
{
    public string Name { get; }
    public List<RuleNode> Children { get; } = [];
    internal bool Bulk;
    readonly Action _changed;

    ImageSource? _icon;
    public ImageSource? Icon { get => _icon; set => Set(ref _icon, value); }

    public RuleGroupNode(string name, Action changed)
    {
        Name = name;
        _changed = changed;
    }

    public bool? IsChecked
    {
        get => Children.All(c => c.IsChecked) ? true : Children.Any(c => c.IsChecked) ? null : false;
        set
        {
            Bulk = true;
            foreach (var c in Children) c.IsChecked = value == true;
            Bulk = false;
            OnPropertyChanged();
            _changed();
        }
    }

    internal void ChildChanged()
    {
        if (Bulk) return;
        OnPropertyChanged(nameof(IsChecked));
        _changed();
    }
}

public sealed class ResultRow
{
    public string Group { get; init; } = "";
    public string Name { get; init; } = "";
    public long Bytes { get; init; }
    public int Files { get; init; }
    public string SizeText => Format.Bytes(Bytes);
    public string FilesText => Files.ToString("N0");
    public string Note { get; init; } = "";
    public ImageSource? Icon { get; init; }
}

public sealed class CleanerViewModel : PageViewModel
{
    public override string NavLabel => "Cleaner";
    public override string Title => "Cleaner";
    public override string Subtitle => "Clear out temporary files, caches and leftovers. Analyze first to see exactly what would go.";
    public override ImageSource Icon => Icons.Cleaner;

    public ObservableCollection<RuleGroupNode> SystemGroups { get; } = [];
    public ObservableCollection<RuleGroupNode> BrowserGroups { get; } = [];
    public ObservableCollection<RuleGroupNode> AppGroups { get; } = [];
    public ObservableCollection<ResultRow> Results { get; } = [];

    string _summary = "Ready when you are.", _headline = "Tick what you'd like cleaned, then press Analyze.", _progressText = "";
    double _progress;
    bool _hasResults;
    public string Summary { get => _summary; set => Set(ref _summary, value); }
    public string Headline { get => _headline; set => Set(ref _headline, value); }
    public string ProgressText { get => _progressText; set => Set(ref _progressText, value); }
    public double Progress { get => _progress; set => Set(ref _progress, value); }
    public bool HasResults { get => _hasResults; set => Set(ref _hasResults, value); }

    public ICommand AnalyzeCommand { get; }
    public ICommand CleanCommand { get; }
    public ICommand CancelCommand { get; }

    CancellationTokenSource? _cts;
    readonly List<RuleNode> _all = [];
    readonly Dictionary<string, ImageSource?> _groupIcons = new();

    public CleanerViewModel()
    {
        AnalyzeCommand = new RelayCommand(Analyze, () => !IsBusy);
        CleanCommand = new RelayCommand(Clean, () => !IsBusy);
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => IsBusy);
        BuildTree();
    }

    void BuildTree()
    {
        var saved = Settings.Current.CheckedRules?.ToHashSet();
        foreach (var rule in RuleCatalog.All(Settings.Current.UseWinApp2).Where(r => r.IsDetected()))
        {
            var target = rule.Category switch { "Browsers" => BrowserGroups, "Applications" => AppGroups, _ => SystemGroups };
            var group = target.FirstOrDefault(g => g.Name == rule.Group);
            if (group == null)
            {
                group = new RuleGroupNode(rule.Group, () => { });
                LoadGroupIcon(group, rule);
                target.Add(group);
            }
            var node = new RuleNode(rule, group, saved?.Contains(rule.Id) ?? rule.DefaultOn);
            group.Children.Add(node);
            _all.Add(node);
        }
    }

    void LoadGroupIcon(RuleGroupNode group, CleanRule rule)
    {
        string? exe = rule.Group switch
        {
            "Windows" => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
            "Advanced" => Path.Combine(Environment.SystemDirectory, "cleanmgr.exe"),
            "Developer tools" => Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            _ => rule.Processes.Select(p => AppPath(p + ".exe")).FirstOrDefault(p => p != null),
        };
        IconLoader.Request(exe, img => { group.Icon = img; _groupIcons[group.Name] = img; });
    }

    static string? AppPath(string exe)
    {
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var k = hive.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{exe}");
                if (k?.GetValue(null) is string p && File.Exists(p.Trim('"'))) return p.Trim('"');
            }
            catch { }
        }
        return null;
    }

    /// <summary>Re-reads the rule list (after community rules are added or removed), keeping what's ticked.</summary>
    public void RebuildRules()
    {
        if (IsBusy) return;
        SaveSelection();
        SystemGroups.Clear(); BrowserGroups.Clear(); AppGroups.Clear(); _all.Clear(); Results.Clear(); HasResults = false;
        BuildTree();
    }

    public void SaveSelection()
    {
        Settings.Current.CheckedRules = _all.Where(n => n.IsChecked).Select(n => n.Rule.Id).ToList();
        Settings.Current.Save();
    }

    static void ApplyKeepList() => CookieCleaner.KeepList = Settings.Current.CookieKeep ?? [];

    List<CleanRule> Selected() => _all.Where(n => n.IsChecked).Select(n => n.Rule).ToList();

    IProgress<CleanProgress> MakeProgress() => new Progress<CleanProgress>(p =>
    {
        Progress = p.Total == 0 ? 0 : p.Done * 100.0 / p.Total;
        if (p.Current.Length > 0) ProgressText = p.Current;
    });

    void Analyze() => Guard(async () =>
    {
        SaveSelection();
        ApplyKeepList();
        var rules = Selected();
        if (rules.Count == 0) { Dialogs.Info("Tick at least one item to analyze."); return; }

        Results.Clear();
        HasResults = false;
        Summary = "Analyzing…";
        Headline = "Measuring what can be cleaned.";
        Status = "Analyzing…";
        _cts = new CancellationTokenSource();
        var sw = Stopwatch.StartNew();
        var results = await CleanEngine.AnalyzeAsync(rules, MakeProgress(), _cts.Token);
        var running = CleanEngine.RunningApps(rules);

        long total = 0;
        foreach (var r in results.Where(r => r.Files > 0))
        {
            total += r.Bytes;
            Results.Add(Row(r, running.ContainsKey(r.Rule.Group) ? "Open right now — FreeKeeper will ask to close it" : ""));
        }
        HasResults = Results.Count > 0;
        Summary = $"Analysis complete – ({sw.Elapsed.TotalSeconds:0.000} secs)";
        Headline = total > 0 ? $"{Format.Bytes(total)} to be removed. (Approximate size)" : "Squeaky clean — nothing to remove.";
        ProgressText = $"Found {results.Sum(r => r.Files):N0} files";
        Progress = 100;
        Status = Headline;
    });

    void Clean() => Guard(async () =>
    {
        SaveSelection();
        ApplyKeepList();
        var rules = Selected();
        if (rules.Count == 0) { Dialogs.Info("Tick at least one item to clean."); return; }

        if (!Settings.Current.SkipCleanConfirm)
        {
            var answer = Dialogs.Show("FreeKeeper", "This will permanently delete the selected files from your system.\n\nAre you sure you want to continue?",
                DialogKind.Warning, "Continue", "Continue, don't ask again", "Cancel");
            if (answer == 1) { Settings.Current.SkipCleanConfirm = true; Settings.Current.Save(); }
            else if (answer != 0) return;
        }

        var running = CleanEngine.RunningApps(rules);
        if (running.Count > 0)
        {
            var list = string.Join("\n", running.Keys.Select(k => "•  " + k));
            var choice = Dialogs.Show("FreeKeeper", $"These programs are open, and need to close so their files can be cleaned:\n\n{list}\n\nClose them now?",
                DialogKind.Question, "Close them", "Skip them", "Cancel");
            if (choice == 0) { Status = "Closing programs…"; await CleanEngine.CloseAppsAsync(running.Values.SelectMany(v => v)); }
            else if (choice == 1) rules = rules.Where(r => !running.ContainsKey(r.Group)).ToList();
            else return;
        }

        Results.Clear();
        HasResults = false;
        Summary = "Cleaning…";
        Headline = "Sweeping up.";
        Status = "Cleaning…";
        _cts = new CancellationTokenSource();
        var sw = Stopwatch.StartNew();
        var results = await CleanEngine.CleanAsync(rules, MakeProgress(), _cts.Token);

        long total = results.Sum(r => r.Bytes);
        int files = results.Sum(r => r.Files), skipped = results.Sum(r => r.Skipped);
        foreach (var r in results.Where(r => r.Files > 0 || r.Skipped > 0))
            Results.Add(Row(r, r.Skipped > 0 ? $"{r.Skipped:N0} in use, left alone" : ""));
        HasResults = Results.Count > 0;
        Summary = $"Cleaning complete – ({sw.Elapsed.TotalSeconds:0.000} secs)";
        Headline = $"{Format.Bytes(total)} removed.";
        ProgressText = skipped > 0 ? $"{files:N0} files removed · {skipped:N0} were in use and left alone" : $"{files:N0} files removed";
        Progress = 100;
        Status = Headline;

        if (total > 0) ActionLog.Add("Cleaner", $"Cleaned {Format.Bytes(total)} ({files:N0} files)");
        CleanStats.Record(total, scheduled: false);
    });

    ResultRow Row(RuleResult r, string note) => new()
    {
        Group = r.Rule.Group, Name = r.Rule.Name, Bytes = r.Bytes, Files = r.Files, Note = note,
        Icon = _groupIcons.GetValueOrDefault(r.Rule.Group),
    };
}
